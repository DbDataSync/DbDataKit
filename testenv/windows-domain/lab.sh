#!/usr/bin/env bash
# The test-domain lab: Windows Server VMs on libvirt/KVM, built by Packer and set up by Ansible. README.md beside this script has the steps.
#
#   lab.sh [--dir DIR] <command> [arguments]
#
#   preflight          check this machine; changes nothing
#   init [--ask]       make the lab's folder: settings, passwords (--ask: type them), the virtio ISO, Ansible collections, Packer plugins
#   host-time          let the lab take its time from this machine's chrony (asks for sudo)
#   image [KIND...]    build the Windows image of each kind (core, desktop; default: the kinds the VMs use) and add it to the storage pool
#   network            make and start the lab's libvirt network
#   create [VM...]     make the VMs from the images and start them (only the named ones when there are names)
#   provision          run the playbook (ansible/site.yml) on the VMs
#   snapshot [NAME]    shut the VMs down, snapshot each one (default name: clean), start them again
#   revert [NAME]      put every VM back to the snapshot and start them
#   up                 image, network, create, provision and snapshot, in that order
#   spike ZIP          copy the spike package to the spike's machines and fill in its settings
#   start [VM...]      start the VMs (domain controllers first), or the named ones
#   stop [VM...]       shut the VMs down (domain controllers last), or the named ones
#   ssas-reset         put the Analysis Services instance on ssas1 back to CI's conformance model and the lab's roles
#   ssas-suite [--zip F]  publish the semantic suite for Windows (or take F), and run it from the ssas_client machine against Analysis Services
#   ssas-check         sign in to Analysis Services as each test user from the ssas_client machine and check what each role gives
#   status             the VMs, their addresses and snapshots
#   console VM         open the VM's screen (virt-viewer)
#   credentials        print the passwords file
#   ansible ARGS...    run ansible with the lab's inventory, such as: lab.sh ansible srv1 -m ansible.windows.win_command -a 'wsl --version'
#   print WHAT         print network, vm NAME, inventory or settings as lab.sh would use them; changes nothing
#   destroy [--images] [--yes]   remove the VMs, their snapshots and the network; --images also removes the images and the storage pool
#
# The lab's folder (--dir, else the environment variable LAB_DIR, else ~/.local/share/dbdatakit-lab) holds the settings (lab.conf), the passwords (secrets.yml), the ISOs, the
# Ansible collections, the generated inventory and the logs (logs/, one per command, passwords replaced by their names). The images and the VMs'
# disks are in the libvirt storage pool (POOL_PATH).
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
LAB_DIR="${LAB_DIR:-${HOME}/.local/share/dbdatakit-lab}"

say() { printf '%s\n' "$*"; }
die() { printf 'lab.sh: %s\n' "$*" >&2; exit 1; }

# ---------------------------------------------------------------------------------------------------------------------------------- settings

declare -a VM_NAMES=()
declare -A VM_IMAGE=() VM_ROLE=() VM_CPUS=() VM_MEMORY=() VM_DISK=() VM_ADDRESS=() VM_CPU_MODE=() VM_FEATURES=()

load_settings() {
    local file="$LAB_DIR/lab.conf"
    [[ -f "$file" ]] || file="$HERE/lab.conf"
    # shellcheck source-path=SCRIPTDIR source=lab.conf
    source "$file"
    HYPERV_MODE="${HYPERV_MODE:-custom}"
    SETTINGS_FILE="$file"
    GATEWAY="$NETWORK_PREFIX.1"
    parse_vms
}

parse_vms() {
    local name image role cpus memory disk address cpu_mode features rest seen_addresses=" " controllers=0
    while read -r name image role cpus memory disk address cpu_mode features rest; do
        [[ -z "${name:-}" || "$name" == \#* ]] && continue
        [[ -z "${features:-}" || -n "${rest:-}" ]] && die "lab.conf, VMS: the line for '$name' needs nine columns (name image role cpus memory_mb disk_gb address cpu_mode features)."
        [[ "$name" =~ ^[a-z][a-z0-9-]{0,14}$ ]] || die "lab.conf, VMS: '$name' is not a computer name (letters, digits and dashes, at most 15, starting with a letter)."
        [[ "$image" == core || "$image" == desktop ]] || die "lab.conf, VMS: $name's image is '$image'; it is core or desktop."
        [[ "$role" == domain_controller || "$role" == domain_member ]] || die "lab.conf, VMS: $name's role is '$role'; it is domain_controller or domain_member."
        [[ "$cpus" =~ ^[0-9]+$ && "$memory" =~ ^[0-9]+$ && "$disk" =~ ^[0-9]+$ ]] || die "lab.conf, VMS: $name's cpus, memory_mb and disk_gb are whole numbers."
        if ! [[ "$address" =~ ^[0-9]+$ ]] || (( address < 2 || address > 99 )); then
            die "lab.conf, VMS: $name's address is '$address'; it is a number from 2 to 99 (100 to 199 are for DHCP)."
        fi
        [[ "$seen_addresses" == *" $address "* ]] && die "lab.conf, VMS: two VMs have the address $address."
        [[ "$cpu_mode" == host-passthrough || "$cpu_mode" == host-model ]] || die "lab.conf, VMS: $name's cpu_mode is '$cpu_mode'; it is host-passthrough or host-model."
        (( disk >= IMAGE_DISK_GB )) || die "lab.conf, VMS: $name's disk is ${disk} GB, smaller than the image's IMAGE_DISK_GB (${IMAGE_DISK_GB} GB)."
        [[ -n "${VM_IMAGE[$name]:-}" ]] && die "lab.conf, VMS: two VMs are named $name."
        local feature list
        IFS=',' read -r -a list <<< "$features"
        for feature in "${list[@]}"; do
            case "$feature" in
                -|spike_identity|wsl|sql_server|iis_windows_auth|spike|spike_remote|ssas|ssas_client) ;;
                *) die "lab.conf, VMS: $name has the feature '$feature', which the playbook does not know" ;;
            esac
        done
        if [[ ",$features," == *",ssas,"* ]]; then
            [[ -n "${SSAS_ISO_URL:-}" && -n "${SSAS_ISO_SHA256:-}" ]] || die "lab.conf: $name has the feature ssas, so SSAS_ISO_URL and SSAS_ISO_SHA256 must be set; copy them from $HERE/lab.conf."
        fi
        [[ "$role" == domain_controller ]] && controllers=$((controllers + 1))
        seen_addresses+="$address "
        VM_NAMES+=("$name")
        VM_IMAGE[$name]="$image"; VM_ROLE[$name]="$role"; VM_CPUS[$name]="$cpus"; VM_MEMORY[$name]="$memory"; VM_DISK[$name]="$disk"
        VM_ADDRESS[$name]="$address"; VM_CPU_MODE[$name]="$cpu_mode"; VM_FEATURES[$name]="$features"
    done <<< "$VMS"
    (( controllers >= 1 )) || die "lab.conf, VMS: no VM has the role domain_controller."
}

vm_ip() { printf '%s.%s' "$NETWORK_PREFIX" "${VM_ADDRESS[$1]}"; }
vm_mac() { printf '52:54:00:db:00:%02x' "${VM_ADDRESS[$1]}"; }
vm_has_feature() { [[ ",${VM_FEATURES[$1]}," == *",$2,"* ]]; }

# Domain controllers first, in the order of the settings, then the members.
vms_in_start_order() {
    local name
    for name in "${VM_NAMES[@]}"; do [[ "${VM_ROLE[$name]}" == domain_controller ]] && printf '%s\n' "$name"; done
    for name in "${VM_NAMES[@]}"; do [[ "${VM_ROLE[$name]}" == domain_member ]] && printf '%s\n' "$name"; done
    return 0
}
vms_in_stop_order() { vms_in_start_order | tac; }

images_in_use() { local name; for name in "${VM_NAMES[@]}"; do printf '%s\n' "${VM_IMAGE[$name]}"; done | sort -u; }

virsh_() { virsh --connect "$LIBVIRT_URI" "$@"; }

# ---------------------------------------------------------------------------------------------------------------------------------- preflight

preflight() {
    local failed=0
    ok() { printf '  ok    %s\n' "$*"; }
    bad() { printf '  FAIL  %s\n' "$*"; failed=1; }
    warn() { printf '  warn  %s\n' "$*"; }
    version_at_least() { [[ "$(printf '%s\n%s\n' "$2" "$1" | sort -V | head -1)" == "$2" ]]; }

    say "Checking this machine for the lab (settings: $SETTINGS_FILE)"
    if [[ -r /etc/os-release ]]; then ok "system: $(. /etc/os-release && printf '%s' "$PRETTY_NAME")"; fi

    if [[ -e /dev/kvm ]]; then
        if [[ -r /dev/kvm && -w /dev/kvm ]]; then ok "/dev/kvm is there and you can use it"; else bad "/dev/kvm is there but you cannot open it: sudo usermod -aG kvm \$USER, then sign in again"; fi
    else
        bad "/dev/kvm is missing: turn on virtualization (VT-x or AMD-V) in the firmware, and load kvm_intel or kvm_amd"
    fi

    local nested="" module=""
    if [[ -r /sys/module/kvm_intel/parameters/nested ]]; then nested="$(cat /sys/module/kvm_intel/parameters/nested)"; module=kvm_intel
    elif [[ -r /sys/module/kvm_amd/parameters/nested ]]; then nested="$(cat /sys/module/kvm_amd/parameters/nested)"; module=kvm_amd
    fi
    case "$nested" in
        Y|y|1) ok "nested virtualization is on ($module)" ;;
        "") bad "nested virtualization: neither kvm_intel nor kvm_amd is loaded" ;;
        *) bad "nested virtualization is off ($module nested=$nested); WSL in srv1 needs it: README.md, \"Build the lab\", step 3" ;;
    esac

    if command -v virsh > /dev/null; then
        if virsh_ version > /dev/null 2>&1; then ok "libvirt: $(virsh_ version 2>/dev/null | sed -n 's/^Using API: //p;s/^Running hypervisor: //p' | paste -sd ', ')"
        else bad "virsh cannot reach $LIBVIRT_URI: install libvirt-daemon-system, sudo usermod -aG libvirt \$USER, then sign in again"; fi
    else
        bad "virsh is missing: sudo apt install libvirt-daemon-system libvirt-clients"
    fi
    if command -v qemu-system-x86_64 > /dev/null; then ok "$(qemu-system-x86_64 --version | head -1)"; else bad "qemu-system-x86_64 is missing: sudo apt install qemu-system-x86"; fi
    if command -v qemu-img > /dev/null; then ok "qemu-img is there"; else bad "qemu-img is missing: sudo apt install qemu-utils"; fi
    if command -v xorriso > /dev/null; then ok "xorriso is there"; else bad "xorriso is missing (Packer makes the lab CD with it): sudo apt install xorriso"; fi
    if command -v virt-viewer > /dev/null; then ok "virt-viewer is there"; else warn "virt-viewer is missing; lab.sh console needs it: sudo apt install virt-viewer"; fi

    if command -v packer > /dev/null; then
        local pv; pv="$(packer version | head -1 | sed 's/^Packer v//')"
        if version_at_least "$pv" 1.11.0; then ok "Packer $pv"; else bad "Packer $pv is older than 1.11.0"; fi
        if packer plugins installed 2>/dev/null | grep -q 'hashicorp/qemu'; then ok "Packer's QEMU plugin is installed"; else bad "Packer's QEMU plugin is missing: lab.sh init"; fi
    else
        bad "Packer is missing: install it from HashiCorp's apt repository (README.md, \"Build the lab\", step 2)"
    fi

    if command -v ansible-playbook > /dev/null; then
        local av; av="$(ansible --version | head -1 | sed -E 's/.*core ([0-9.]+).*/\1/')"
        if version_at_least "$av" 2.16.0; then ok "ansible-core $av"; else bad "ansible-core $av is older than 2.16"; fi
        local python; python="$(head -1 "$(command -v ansible-playbook)" | sed -E 's/^#! *//; s/^\/usr\/bin\/env +//')"
        if $python -c 'import winrm' 2> /dev/null; then ok "pywinrm is there for Ansible's Python ($python)"; else bad "pywinrm is missing for Ansible's Python ($python): sudo apt install python3-winrm"; fi
        local collection missing=""
        for collection in ansible.windows microsoft.ad; do
            ANSIBLE_COLLECTIONS_PATH="$LAB_DIR/collections" ansible-galaxy collection list "$collection" > /dev/null 2>&1 || missing+=" $collection"
        done
        if [[ -z "$missing" ]]; then ok "the Ansible collections are installed"; else bad "the Ansible collections are missing:$missing: lab.sh init"; fi
    else
        bad "Ansible is missing: sudo apt install ansible-core python3-winrm"
    fi

    if [[ "$TIME_SOURCE" == host ]]; then
        if command -v chronyc > /dev/null; then
            if [[ -f /etc/chrony/conf.d/dbdatakit-lab.conf ]]; then ok "chrony serves the lab's network"; else warn "chrony does not serve the lab's network yet: lab.sh host-time"; fi
        else
            bad "TIME_SOURCE=host needs chrony on this machine: sudo apt install chrony, or set TIME_SOURCE to an NTP server in lab.conf"
        fi
    fi

    local need_mb=0 name
    for name in "${VM_NAMES[@]}"; do need_mb=$((need_mb + VM_MEMORY[$name])); done
    local avail_mb; avail_mb=$(( $(awk '/^MemAvailable:/ {print $2}' /proc/meminfo) / 1024 ))
    if (( avail_mb >= need_mb + 2048 )); then ok "memory: ${avail_mb} MB available, the VMs take ${need_mb} MB (an image build takes ${BUILD_MEMORY_MB} MB)"
    else bad "memory: ${avail_mb} MB available, the VMs take ${need_mb} MB and the machine needs about 2048 MB beside them"; fi

    local disk_need_gb=$(( 30 * $(images_in_use | wc -l) + 30 * ${#VM_NAMES[@]} ))
    local pool_fs="$POOL_PATH"; while [[ ! -d "$pool_fs" ]]; do pool_fs="$(dirname "$pool_fs")"; done
    local pool_free_gb; pool_free_gb=$(( $(df -Pk "$pool_fs" | awk 'NR==2 {print $4}') / 1024 / 1024 ))
    if (( pool_free_gb >= disk_need_gb )); then ok "disk: ${pool_free_gb} GB free at $pool_fs (the images and VMs take about ${disk_need_gb} GB)"
    else bad "disk: ${pool_free_gb} GB free at $pool_fs; the images and VMs take about ${disk_need_gb} GB"; fi
    mkdir -p "$LAB_DIR"
    local lab_free_gb; lab_free_gb=$(( $(df -Pk "$LAB_DIR" | awk 'NR==2 {print $4}') / 1024 / 1024 ))
    if (( lab_free_gb >= 60 )); then ok "disk: ${lab_free_gb} GB free at $LAB_DIR (an image build writes up to 40 GB there)"
    else bad "disk: ${lab_free_gb} GB free at $LAB_DIR; an image build writes up to 40 GB there"; fi

    if [[ -f "$WINDOWS_ISO" ]]; then ok "the Windows ISO: $WINDOWS_ISO"; else bad "the Windows ISO is not at $WINDOWS_ISO (README.md, \"Build the lab\", step 5)"; fi
    if [[ -f "$VIRTIO_ISO" ]]; then ok "the virtio ISO: $VIRTIO_ISO"; else bad "the virtio ISO is not at $VIRTIO_ISO: lab.sh init"; fi
    if [[ -f "$LAB_DIR/secrets.yml" ]]; then ok "the passwords: $LAB_DIR/secrets.yml"; else bad "no passwords yet: lab.sh init"; fi

    if (( failed )); then say "Fix the lines marked FAIL, then run lab.sh preflight again."; return 1; fi
    say "This machine is ready for the lab."
}

# ---------------------------------------------------------------------------------------------------------------------------------- init

new_password() {
    # Letters and digits, then a fixed tail that meets Windows' complexity rule. No character needs quoting in XML, YAML or PowerShell.
    printf '%s-Lb7' "$(LC_ALL=C tr -dc 'A-Za-z0-9' < /dev/urandom | head -c 20)"
}

ask_password() {
    local label="$1" first second
    while true; do
        read -r -s -p "$label: " first; printf '\n' >&2
        read -r -s -p "$label, again: " second; printf '\n' >&2
        [[ "$first" == "$second" ]] || { say "The two did not match." >&2; continue; }
        [[ "$first" =~ ^[A-Za-z0-9._@%+=:,/-]{12,}$ ]] || { say "Use at least 12 letters, digits or . _ @ % + = : , / - (other characters break the files the password goes into)." >&2; continue; }
        printf '%s' "$first"; return
    done
}

init() {
    local ask=0
    [[ "${1:-}" == --ask ]] && ask=1
    mkdir -p "$LAB_DIR/iso"
    chmod 700 "$LAB_DIR"
    if [[ ! -f "$LAB_DIR/lab.conf" ]]; then
        cp "$HERE/lab.conf" "$LAB_DIR/lab.conf"
        say "Wrote the settings: $LAB_DIR/lab.conf"
    fi
    load_settings

    if [[ -f "$LAB_DIR/secrets.yml" ]]; then
        say "The passwords are kept: $LAB_DIR/secrets.yml"
    else
        local admin safe_mode service user
        if (( ask )); then
            admin="$(ask_password 'The Administrator password (local, then the domain'"'"'s)')"
            safe_mode="$(ask_password 'The directory services restore mode password')"
            service="$(ask_password "The password of the spike's service account ($SPIKE_SERVICE_ACCOUNT)")"
            user="$(ask_password "The password of the test user ($SPIKE_TEST_USER)")"
        else
            admin="$(new_password)"; safe_mode="$(new_password)"; service="$(new_password)"; user="$(new_password)"
        fi
        (umask 077 && cat > "$LAB_DIR/secrets.yml" <<EOF
# The test-domain lab's passwords. Never commit this file. lab.sh credentials prints it.
lab_admin_password: "$admin"
lab_safe_mode_password: "$safe_mode"
spike_service_account_password: "$service"
spike_user_password: "$user"
ssas_service_account_password: "$(new_password)"
ssas_user_password: "$(new_password)"
EOF
        )
        say "Wrote the passwords: $LAB_DIR/secrets.yml (only you can read it)"
    fi
    # A file made before the SSAS VM existed lacks its two passwords.
    local added name
    for name in ssas_service_account_password ssas_user_password; do
        grep -q "^$name:" "$LAB_DIR/secrets.yml" || { printf '%s: "%s"\n' "$name" "$(new_password)" >> "$LAB_DIR/secrets.yml"; added+=" $name"; }
    done
    [[ -z "${added:-}" ]] || say "Added to the passwords:$added"

    if [[ ! -f "$VIRTIO_ISO" ]]; then
        say "Downloading the virtio drivers ISO from $VIRTIO_ISO_URL"
        curl -fL --retry 3 -o "$VIRTIO_ISO.part" "$VIRTIO_ISO_URL"
        mv "$VIRTIO_ISO.part" "$VIRTIO_ISO"
        say "SHA-256 of the virtio ISO: $(sha256sum "$VIRTIO_ISO" | cut -d' ' -f1)"
    fi

    command -v ansible-galaxy > /dev/null || die "Ansible is missing: sudo apt install ansible-core python3-winrm"
    ANSIBLE_COLLECTIONS_PATH="$LAB_DIR/collections" ansible-galaxy collection install -r "$HERE/ansible/requirements.yml" -p "$LAB_DIR/collections"
    command -v packer > /dev/null || die "Packer is missing: install it from HashiCorp's apt repository (README.md, \"Build the lab\", step 2)"
    packer init "$HERE/packer"
    [[ -f "$WINDOWS_ISO" ]] || say "Next: save the Windows Server 2025 evaluation ISO as $WINDOWS_ISO (README.md, \"Build the lab\", step 5)."
    say "Next: lab.sh preflight"
}

# ---------------------------------------------------------------------------------------------------------------------------------- host time

host_time() {
    [[ "$TIME_SOURCE" == host ]] || die "TIME_SOURCE is '$TIME_SOURCE' in lab.conf, so the lab does not take its time from this machine."
    command -v chronyc > /dev/null || die "chrony is missing: sudo apt install chrony"
    local file=/etc/chrony/conf.d/dbdatakit-lab.conf
    say "Writing $file (sudo): chrony answers time requests from $NETWORK_PREFIX.0/24"
    printf '# The DbDataKit test-domain lab (testenv/windows-domain): its domain controller takes its time from this machine.\nallow %s.0/24\n' "$NETWORK_PREFIX" \
        | sudo tee "$file" > /dev/null
    sudo systemctl restart chrony
    if command -v ufw > /dev/null && sudo ufw status | grep -q '^Status: active'; then
        say "ufw is active: allowing NTP (UDP 123) in on $NETWORK_BRIDGE"
        sudo ufw allow in on "$NETWORK_BRIDGE" to any port 123 proto udp
    fi
}

# ---------------------------------------------------------------------------------------------------------------------------------- pool

ensure_pool() {
    if ! virsh_ pool-info "$POOL_NAME" > /dev/null 2>&1; then
        say "Making the storage pool $POOL_NAME at $POOL_PATH"
        virsh_ pool-define-as "$POOL_NAME" dir --target "$POOL_PATH" > /dev/null
        virsh_ pool-build "$POOL_NAME" > /dev/null
        virsh_ pool-autostart "$POOL_NAME" > /dev/null
    fi
    if [[ "$(virsh_ pool-info "$POOL_NAME" | awk '/^State:/ {print $2}')" != running ]]; then virsh_ pool-start "$POOL_NAME" > /dev/null; fi
    virsh_ pool-refresh "$POOL_NAME" > /dev/null
}

volume_exists() { virsh_ vol-info --pool "$POOL_NAME" "$1" > /dev/null 2>&1; }

# ---------------------------------------------------------------------------------------------------------------------------------- image

stage_cd() {
    local kind="$1" dir="$LAB_DIR/build/cd-$1"
    [[ -d "$dir" ]] && chmod -R u+w "$dir" && rm -rf "$dir"
    mkdir -p "$dir/lab/drivers"
    local driver
    for driver in viostor NetKVM Balloon vioserial viorng; do
        xorriso -osirrox on -indev "$VIRTIO_ISO" -extract "/$driver/$VIRTIO_WINDOWS/amd64" "$dir/lab/drivers/$driver" > /dev/null 2>&1 \
            || die "the virtio ISO has no /$driver/$VIRTIO_WINDOWS/amd64; set VIRTIO_WINDOWS in lab.conf to a folder it has (such as 2k22)"
    done
    xorriso -osirrox on -indev "$VIRTIO_ISO" -extract /virtio-win-gt-x64.msi "$dir/lab/virtio-win-gt-x64.msi" > /dev/null 2>&1 \
        || die "the virtio ISO has no virtio-win-gt-x64.msi"
    xorriso -osirrox on -indev "$VIRTIO_ISO" -extract /guest-agent/qemu-ga-x86_64.msi "$dir/lab/qemu-ga-x86_64.msi" > /dev/null 2>&1 \
        || die "the virtio ISO has no guest-agent/qemu-ga-x86_64.msi"
    cp "$HERE"/packer/guest/*.ps1 "$dir/lab/"
    chmod -R u+w "$dir"
    say "Staged the lab CD for the $kind image: $dir/lab" >&2
}

secret() { sed -n "s/^$1: \"\(.*\)\"$/\1/p" "$LAB_DIR/secrets.yml"; }

image() {
    local missing=0 kinds=()
    [[ "${1:-}" == --missing ]] && { missing=1; shift; }
    kinds=("$@")
    (( ${#kinds[@]} )) || mapfile -t kinds < <(images_in_use)
    [[ -f "$WINDOWS_ISO" ]] || die "the Windows ISO is not at $WINDOWS_ISO (README.md, \"Build the lab\", step 5)"
    [[ -f "$LAB_DIR/secrets.yml" ]] || die "no passwords yet: lab.sh init"
    ensure_pool
    local kind
    for kind in "${kinds[@]}"; do
        [[ "$kind" == core || "$kind" == desktop ]] || die "the image kinds are core and desktop, not '$kind'"
        local volume="base-$kind.qcow2" index output="$LAB_DIR/build/$kind" name
        if (( missing )) && volume_exists "$volume"; then say "The $kind image is there: $volume"; continue; fi
        if volume_exists "$volume"; then
            for name in "${VM_NAMES[@]}"; do
                [[ "${VM_IMAGE[$name]}" == "$kind" ]] && volume_exists "$name.qcow2" \
                    && die "$name's disk is made from $volume; lab.sh destroy first, then build the image again"
            done
            virsh_ vol-delete --pool "$POOL_NAME" "$volume" > /dev/null
        fi
        if [[ "$kind" == core ]]; then index="$IMAGE_INDEX_CORE"; else index="$IMAGE_INDEX_DESKTOP"; fi
        stage_cd "$kind"
        rm -rf "$output"
        local checksum=none
        [[ -n "$WINDOWS_ISO_SHA256" ]] && checksum="sha256:$WINDOWS_ISO_SHA256"
        say "Building the $kind image with Packer (Windows Setup, then Windows updates: this takes one to two hours)"
        local packer_log_file; packer_log_file="$(packer_log "$kind")"
        say "Packer's detailed log: $packer_log_file"
        PKR_VAR_admin_password="$(secret lab_admin_password)" PACKER_LOG=1 PACKER_LOG_PATH="$packer_log_file" packer build -color=false \
            -var "edition=$kind" -var "image_index=$index" -var "iso_path=$WINDOWS_ISO" -var "iso_checksum=$checksum" \
            -var "cd_dir=$LAB_DIR/build/cd-$kind" -var "output_dir=$output" -var "image_name=$volume" \
            -var "windows_updates=$WINDOWS_UPDATES" -var "cpus=$BUILD_CPUS" -var "memory_mb=$BUILD_MEMORY_MB" -var "disk_gb=$IMAGE_DISK_GB" \
            "$HERE/packer" || { redact_file "$packer_log_file"; die "Packer could not build the $kind image; its log: $packer_log_file"; }
        redact_file "$packer_log_file"
        say "Adding $volume to the storage pool $POOL_NAME"
        virsh_ vol-create-as "$POOL_NAME" "$volume" "$(stat -c %s "$output/$volume")" --format qcow2 > /dev/null
        virsh_ vol-upload --pool "$POOL_NAME" --sparse "$volume" "$output/$volume"
        virsh_ pool-refresh "$POOL_NAME" > /dev/null
        rm -rf "$output"
        chmod -R u+w "$LAB_DIR/build/cd-$kind" && rm -rf "$LAB_DIR/build/cd-$kind"
    done
}

# ---------------------------------------------------------------------------------------------------------------------------------- network

network_xml() {
    local name
    cat <<EOF
<network>
  <name>$NETWORK_NAME</name>
  <forward mode='nat'/>
  <bridge name='$NETWORK_BRIDGE' stp='on' delay='0'/>
  <dns>
    <forwarder domain='$DOMAIN' addr='$(first_controller_ip)'/>
  </dns>
  <ip address='$GATEWAY' netmask='255.255.255.0'>
    <dhcp>
      <range start='$NETWORK_PREFIX.100' end='$NETWORK_PREFIX.199'/>
EOF
    for name in "${VM_NAMES[@]}"; do
        printf "      <host mac='%s' name='%s' ip='%s'/>\n" "$(vm_mac "$name")" "$name" "$(vm_ip "$name")"
    done
    cat <<EOF
    </dhcp>
  </ip>
</network>
EOF
}

first_controller_ip() { vm_ip "$(vms_in_start_order | head -1)"; }

network() {
    local file="$LAB_DIR/network.xml"
    mkdir -p "$LAB_DIR"
    network_xml > "$file"
    if virsh_ net-info "$NETWORK_NAME" > /dev/null 2>&1; then
        say "The network $NETWORK_NAME is there"
    else
        say "Making the network $NETWORK_NAME ($NETWORK_PREFIX.0/24, NAT, bridge $NETWORK_BRIDGE)"
        virsh_ net-define "$file" > /dev/null
        virsh_ net-autostart "$NETWORK_NAME" > /dev/null
    fi
    if [[ "$(virsh_ net-info "$NETWORK_NAME" | awk '/^Active:/ {print $2}')" != yes ]]; then virsh_ net-start "$NETWORK_NAME" > /dev/null; fi
}

# ---------------------------------------------------------------------------------------------------------------------------------- VMs

# The Hyper-V enlightenments libvirt gives a Windows guest: `passthrough` tells it every one QEMU and KVM offer, which a guest that runs Hyper-V
# itself (srv1 with the Hyper-V role) wants; `custom` is the short list WSL and Windows need.
hyperv_features() {
    case "$HYPERV_MODE" in
        passthrough) printf "    <hyperv mode='passthrough'/>" ;;
        custom) cat <<HV
    <hyperv mode='custom'>
      <relaxed state='on'/>
      <vapic state='on'/>
      <spinlocks state='on' retries='8191'/>
      <vpindex state='on'/>
      <runtime state='on'/>
      <synic state='on'/>
      <stimer state='on'/>
      <reset state='on'/>
      <frequencies state='on'/>
    </hyperv>
HV
            ;;
        *) die "lab.conf: HYPERV_MODE is '$HYPERV_MODE'; it is custom or passthrough." ;;
    esac
}

vm_xml() {
    local name="$1" disk_path="$2"
    cat <<EOF
<domain type='kvm'>
  <name>$name</name>
  <title>DbDataKit lab: $name (${VM_ROLE[$name]})</title>
  <description>The DbDataKit test-domain lab (testenv/windows-domain). Features: ${VM_FEATURES[$name]}</description>
  <memory unit='MiB'>${VM_MEMORY[$name]}</memory>
  <currentMemory unit='MiB'>${VM_MEMORY[$name]}</currentMemory>
  <vcpu placement='static'>${VM_CPUS[$name]}</vcpu>
  <os>
    <type arch='x86_64' machine='q35'>hvm</type>
    <boot dev='hd'/>
  </os>
  <features>
    <acpi/>
    <apic/>
$(hyperv_features)
    <vmport state='off'/>
  </features>
  <cpu mode='${VM_CPU_MODE[$name]}' check='none'/>
  <clock offset='utc'>
    <timer name='rtc' tickpolicy='catchup'/>
    <timer name='pit' tickpolicy='delay'/>
    <timer name='hpet' present='no'/>
    <timer name='hypervclock' present='yes'/>
  </clock>
  <on_poweroff>destroy</on_poweroff>
  <on_reboot>restart</on_reboot>
  <on_crash>destroy</on_crash>
  <pm>
    <suspend-to-mem enabled='no'/>
    <suspend-to-disk enabled='no'/>
  </pm>
  <devices>
    <disk type='file' device='disk'>
      <driver name='qemu' type='qcow2' discard='unmap'/>
      <source file='$disk_path'/>
      <target dev='vda' bus='virtio'/>
    </disk>
    <controller type='usb' model='qemu-xhci'/>
    <interface type='network'>
      <mac address='$(vm_mac "$name")'/>
      <source network='$NETWORK_NAME'/>
      <model type='virtio'/>
    </interface>
    <channel type='unix'>
      <target type='virtio' name='org.qemu.guest_agent.0'/>
    </channel>
    <input type='tablet' bus='usb'/>
    <graphics type='vnc' autoport='yes'>
      <listen type='address' address='127.0.0.1'/>
    </graphics>
    <video>
      <model type='vga'/>
    </video>
    <memballoon model='virtio'/>
    <rng model='virtio'>
      <backend model='random'>/dev/urandom</backend>
    </rng>
  </devices>
</domain>
EOF
}

vm_exists() { virsh_ dominfo "$1" > /dev/null 2>&1; }
vm_state() { virsh_ domstate "$1" 2> /dev/null | head -1; }

wait_for_winrm() {
    local name="$1" ip seconds="${2:-1800}" waited=0
    ip="$(vm_ip "$name")"
    say "Waiting for WinRM on $name ($ip:5985)"
    until timeout 2 bash -c "exec 3<>/dev/tcp/$ip/5985" 2> /dev/null; do
        (( waited >= seconds )) && die "$name does not answer on $ip:5985 after $seconds s; look at its screen: lab.sh console $name"
        sleep 10; waited=$((waited + 10))
    done
}

# The VMs named as arguments, or every VM of lab.conf when there are none; a name lab.conf does not have stops the command.
chosen_vms() {
    local name
    for name in "$@"; do [[ -n "${VM_IMAGE[$name]:-}" ]] || die "lab.conf has no VM named '$name'"; done
    if (( $# )); then printf '%s\n' "$@"; else printf '%s\n' "${VM_NAMES[@]}"; fi
}

create() {
    ensure_pool
    network
    local name kind volume disk_path file
    for name in $(chosen_vms "$@"); do
        kind="${VM_IMAGE[$name]}"
        volume_exists "base-$kind.qcow2" || die "the $kind image is missing: lab.sh image $kind"
        if ! volume_exists "$name.qcow2"; then
            say "Making $name's disk on base-$kind.qcow2"
            virsh_ vol-create-as "$POOL_NAME" "$name.qcow2" "${VM_DISK[$name]}G" --format qcow2 \
                --backing-vol "$(virsh_ vol-path --pool "$POOL_NAME" "base-$kind.qcow2")" --backing-vol-format qcow2 > /dev/null
        fi
        disk_path="$(virsh_ vol-path --pool "$POOL_NAME" "$name.qcow2")"
        if ! vm_exists "$name"; then
            file="$LAB_DIR/$name.xml"
            vm_xml "$name" "$disk_path" > "$file"
            say "Defining $name (${VM_CPUS[$name]} processors, ${VM_MEMORY[$name]} MB, $(vm_ip "$name"))"
            virsh_ define "$file" > /dev/null
        fi
        # A VM added to a lab whose network exists has no address reservation yet, and would start on a DHCP address.
        if ! virsh_ net-dumpxml "$NETWORK_NAME" | grep -q "name='$name'"; then
            say "Reserving $(vm_ip "$name") for $name on the network $NETWORK_NAME"
            virsh_ net-update "$NETWORK_NAME" add ip-dhcp-host "<host mac='$(vm_mac "$name")' name='$name' ip='$(vm_ip "$name")'/>" --live --config > /dev/null
        fi
    done
    write_inventory
    start "$@"
}

start() {
    local name chosen
    chosen=" $(chosen_vms "$@" | tr '\n' ' ') "
    for name in $(vms_in_start_order); do
        [[ "$chosen" == *" $name "* ]] || continue
        vm_exists "$name" || die "$name is not defined: lab.sh create"
        [[ "$(vm_state "$name")" == running ]] || { say "Starting $name"; virsh_ start "$name" > /dev/null; }
        wait_for_winrm "$name"
    done
}

shut_down() {
    local name="$1" waited=0
    [[ "$(vm_state "$name")" == "shut off" ]] && return 0
    say "Shutting $name down"
    # The QEMU guest agent first; the power button when the agent does not answer.
    virsh_ shutdown "$name" --mode agent,acpi > /dev/null
    until [[ "$(vm_state "$name")" == "shut off" ]]; do
        (( waited >= 600 )) && die "$name did not shut down in 10 minutes; look at its screen (lab.sh console $name), or force it off: virsh -c $LIBVIRT_URI destroy $name"
        sleep 5; waited=$((waited + 5))
    done
}

stop() {
    local name chosen
    chosen=" $(chosen_vms "$@" | tr '\n' ' ') "
    for name in $(vms_in_stop_order); do
        [[ "$chosen" == *" $name "* ]] || continue
        vm_exists "$name" && shut_down "$name"
    done
    return 0
}

snapshot() {
    local snap="${1:-clean}" name
    stop
    for name in "${VM_NAMES[@]}"; do
        if virsh_ snapshot-info "$name" "$snap" > /dev/null 2>&1; then
            say "Replacing $name's snapshot $snap"
            virsh_ snapshot-delete "$name" "$snap" > /dev/null
        fi
        virsh_ snapshot-create-as "$name" "$snap" --description "DbDataKit lab, taken by lab.sh snapshot" --atomic > /dev/null
        say "Snapshot $snap of $name taken"
    done
    start
}

revert() {
    local snap="${1:-clean}" name
    for name in "${VM_NAMES[@]}"; do
        virsh_ snapshot-info "$name" "$snap" > /dev/null 2>&1 || die "$name has no snapshot $snap: lab.sh snapshot $snap"
    done
    for name in $(vms_in_stop_order); do
        [[ "$(vm_state "$name")" == "shut off" ]] || virsh_ destroy "$name" > /dev/null
        virsh_ snapshot-revert "$name" "$snap"
        say "$name is back at snapshot $snap"
    done
    start
}

status() {
    local name state snaps
    printf '%-8s %-10s %-18s %-16s %-9s %s\n' VM state role address image snapshots
    for name in "${VM_NAMES[@]}"; do
        state="$(vm_state "$name")"; [[ -n "$state" ]] || state="not made"
        snaps="$(virsh_ snapshot-list "$name" --name 2> /dev/null | sed '/^$/d' | paste -sd ',')"
        printf '%-8s %-10s %-18s %-16s %-9s %s\n' "$name" "$state" "${VM_ROLE[$name]}" "$(vm_ip "$name")" "${VM_IMAGE[$name]}" "${snaps:--}"
    done
}

destroy() {
    local images=0 yes=0 arg name
    for arg in "$@"; do
        case "$arg" in --images) images=1 ;; --yes) yes=1 ;; *) die "destroy takes --images and --yes, not '$arg'" ;; esac
    done
    if (( ! yes )); then
        local what="the VMs (${VM_NAMES[*]}), their disks and snapshots, and the network $NETWORK_NAME"
        (( images )) && what+=", the images and the storage pool $POOL_NAME"
        read -r -p "Remove $what? Type yes: " arg
        [[ "$arg" == yes ]] || die "nothing removed"
    fi
    for name in "${VM_NAMES[@]}"; do
        if vm_exists "$name"; then
            [[ "$(vm_state "$name")" == "shut off" ]] || virsh_ destroy "$name" > /dev/null
            virsh_ undefine "$name" --snapshots-metadata > /dev/null
            say "Removed $name"
        fi
        volume_exists "$name.qcow2" && virsh_ vol-delete --pool "$POOL_NAME" "$name.qcow2" > /dev/null
    done
    if virsh_ net-info "$NETWORK_NAME" > /dev/null 2>&1; then
        [[ "$(virsh_ net-info "$NETWORK_NAME" | awk '/^Active:/ {print $2}')" == yes ]] && virsh_ net-destroy "$NETWORK_NAME" > /dev/null
        virsh_ net-undefine "$NETWORK_NAME" > /dev/null
        say "Removed the network $NETWORK_NAME"
    fi
    if (( images )) && virsh_ pool-info "$POOL_NAME" > /dev/null 2>&1; then
        local kind
        for kind in core desktop; do volume_exists "base-$kind.qcow2" && virsh_ vol-delete --pool "$POOL_NAME" "base-$kind.qcow2" > /dev/null; done
        virsh_ pool-destroy "$POOL_NAME" > /dev/null || true
        virsh_ pool-delete "$POOL_NAME" > /dev/null
        virsh_ pool-undefine "$POOL_NAME" > /dev/null
        say "Removed the images and the storage pool $POOL_NAME"
    fi
    say "The settings and passwords stay in $LAB_DIR."
}

# ---------------------------------------------------------------------------------------------------------------------------------- Ansible

inventory_yaml() {
    local name group
    local time_source="$TIME_SOURCE"
    [[ "$time_source" == host ]] && time_source="$GATEWAY"
    cat <<EOF
# Written by lab.sh from $SETTINGS_FILE; lab.sh writes it again before each run.
all:
  vars:
    ansible_connection: winrm
    ansible_port: 5985
    ansible_winrm_scheme: http
    ansible_winrm_transport: ntlm
    ansible_user: Administrator
    ansible_password: "{{ lab_admin_password }}"
    ansible_become_method: ansible.builtin.runas
    ansible_become_user: Administrator
    ansible_become_password: "{{ lab_admin_password }}"
    lab_domain: "$DOMAIN"
    lab_netbios_name: "$NETBIOS_NAME"
    lab_gateway: "$GATEWAY"
    lab_time_source: "$time_source"
    lab_sql_server_package: "${SQL_SERVER_PACKAGE:-}"
    lab_sql_server_package_url: "${SQL_SERVER_PACKAGE_URL:-}"
    lab_ssas_iso_url: "${SSAS_ISO_URL:-}"
    lab_ssas_iso_sha256: "${SSAS_ISO_SHA256:-}"
    ssas_service_account: "${SSAS_SERVICE_ACCOUNT:-svc-ssas}"
    spike_service_account: "$SPIKE_SERVICE_ACCOUNT"
    spike_spn_host: "$SPIKE_SPN_HOST"
    spike_test_user: "$SPIKE_TEST_USER"
    spike_test_group: "$SPIKE_TEST_GROUP"
  children:
    lab:
      hosts:
EOF
    for name in "${VM_NAMES[@]}"; do
        printf '        %s:\n          ansible_host: "%s"\n          lab_image: "%s"\n' "$name" "$(vm_ip "$name")" "${VM_IMAGE[$name]}"
    done
    for group in domain_controller domain_member spike_identity wsl sql_server iis_windows_auth spike spike_remote ssas ssas_client; do
        local members=()
        for name in $(vms_in_start_order); do
            if [[ "${VM_ROLE[$name]}" == "$group" ]] || vm_has_feature "$name" "$group"; then members+=("$name"); fi
        done
        if (( ${#members[@]} )); then
            printf '    %s:\n      hosts:\n' "$group"
            printf '        %s:\n' "${members[@]}"
        else
            printf '    %s: {}\n' "$group"
        fi
    done
}

write_inventory() { inventory_yaml > "$LAB_DIR/inventory.yml"; }

run_ansible() {
    local command="$1"; shift
    [[ -f "$LAB_DIR/secrets.yml" ]] || die "no passwords yet: lab.sh init"
    write_inventory
    ANSIBLE_CONFIG="$HERE/ansible/ansible.cfg" ANSIBLE_COLLECTIONS_PATH="$LAB_DIR/collections" \
        "$command" -i "$LAB_DIR/inventory.yml" -e "@$LAB_DIR/secrets.yml" "$@"
}

provision() { run_ansible ansible-playbook "$HERE/ansible/site.yml" "$@"; }

# Puts the Analysis Services instance back to CI's conformance model and the lab's roles (ansible/ssas-reset.yml).
ssas_reset() { run_ansible ansible-playbook "$HERE/ansible/ssas-reset.yml" "$@"; }

# Signs in to Analysis Services as each test user from the machine with the feature ssas_client and checks what each role gives (ansible/ssas-check.yml).
ssas_check() { run_ansible ansible-playbook "$HERE/ansible/ssas-check.yml" "$@"; }

# Publishes the semantic suite for Windows from this checkout (the DuckDB engine for win-x64 comes with it), packs it, and runs it from the machine with the
# feature ssas_client against Analysis Services as the server administrator user (ansible/ssas-suite.yml). `--zip FILE` runs a suite packed earlier.
ssas_suite() {
    local zip="$LAB_DIR/build/ssas-suite.zip" repo
    if [[ "${1:-}" == --zip ]]; then
        zip="${2:-}"; [[ -f "$zip" ]] || die "--zip needs the suite's zip"; shift 2
    else
        repo="$(realpath "$HERE/../..")"
        command -v dotnet > /dev/null || die "the .NET SDK is missing: this machine publishes the suite for Windows (README.md, \"Analysis Services\")"
        mkdir -p "$LAB_DIR/build"
        rm -rf "$LAB_DIR/build/ssas-suite" "$zip"
        "$repo/scripts/fetch-duckdb.sh" win-x64
        dotnet publish "$repo/Shared/tests/DbDataKit.Semantic.Tests" -r win-x64 --self-contained -c Release -o "$LAB_DIR/build/ssas-suite"
        python3 -I -c 'import shutil, sys; shutil.make_archive(sys.argv[1], "zip", sys.argv[2])' "${zip%.zip}" "$LAB_DIR/build/ssas-suite"
    fi
    run_ansible ansible-playbook "$HERE/ansible/ssas-suite.yml" -e "ssas_suite_zip=$(realpath "$zip")" "$@"
}

spike() {
    local zip="${1:-}"
    [[ -n "$zip" && -f "$zip" ]] || die "give the spike package's zip: lab.sh spike ~/Downloads/dbdatakit-spike.zip"
    run_ansible ansible-playbook "$HERE/ansible/spike.yml" -e "spike_package_zip=$(realpath "$zip")"
}

# ---------------------------------------------------------------------------------------------------------------------------------- logs

# Each command that changes or checks the lab writes what it prints to $LAB_DIR/logs/<time>-<command>.log, and the image build writes Packer's
# own detailed log beside it. Every password of secrets.yml is replaced by its name, on the screen and in the logs, so a log can be sent as it
# is. Commands that ask a question (init, destroy, host-time) are not logged: a filtered stream shows a question only after its line ends.

redact_script() {
    local name value escaped
    [[ -f "$LAB_DIR/secrets.yml" ]] || return 0
    while IFS= read -r name; do
        value="$(secret "$name")"
        [[ -n "$value" ]] || continue
        escaped="$(printf '%s' "$value" | sed 's/[]\/$*.^[]/\\&/g')"
        printf 's/%s/<%s>/g\n' "$escaped" "$name"
    done < <(sed -n 's/^\([a-z_]*\): ".*"$/\1/p' "$LAB_DIR/secrets.yml")
}

start_log() {
    LOG_DIR="$LAB_DIR/logs"
    mkdir -p "$LOG_DIR"
    LOG_STAMP="$(date +%Y%m%d-%H%M%S)"
    LOG_FILE="$LOG_DIR/$LOG_STAMP-$1.log"
    REDACT_FILE="$LOG_DIR/.redact"
    (umask 077 && redact_script > "$REDACT_FILE")
    [[ -s "$REDACT_FILE" ]] || printf 's/^$//\n' > "$REDACT_FILE"
    exec 3>&1 4>&2
    exec > >(sed -u -f "$REDACT_FILE" | tee -a "$LOG_FILE") 2>&1
    LOG_PID=$!
    say "lab.sh $* ($(date -Is)); the log: $LOG_FILE"
    trap end_log EXIT
}

end_log() {
    local status=$?
    exec 1>&3 2>&4
    wait "$LOG_PID" 2> /dev/null || true
    rm -f "$REDACT_FILE"
    if (( status == 0 )); then say "Done. The log: $LOG_FILE"
    else say "lab.sh stopped with an error. Send $LOG_FILE (and the Packer log beside it, if there is one) with the output of lab.sh status."; fi
    exit "$status"
}

# Packer's detailed log, redacted once Packer has finished.
packer_log() { printf '%s/%s-packer-%s.log' "$LOG_DIR" "$LOG_STAMP" "$1"; }
redact_file() { [[ -f "$1" && -f "$REDACT_FILE" ]] && sed -i -f "$REDACT_FILE" "$1"; return 0; }

# ---------------------------------------------------------------------------------------------------------------------------------- main

if [[ "${1:-}" == --dir ]]; then
    [[ -n "${2:-}" ]] || die "--dir needs a folder"
    LAB_DIR="$(realpath -m "$2")"; shift 2
fi
command="${1:-}"
[[ -n "$command" ]] || { sed -n '2,/^set -euo/p' "${BASH_SOURCE[0]}" | sed '$d; s/^# \{0,1\}//'; exit 2; }
shift

case "$command" in
    init) init "$@"; exit 0 ;;
esac
load_settings

case "$command" in
    preflight|image|network|create|provision|snapshot|revert|up|spike|start|stop|ansible|ssas-reset|ssas-check|ssas-suite) start_log "$command" "$@" ;;
esac

case "$command" in
    preflight) preflight ;;
    host-time) host_time ;;
    image) image "$@" ;;
    network) ensure_pool; network ;;
    create) create "$@" ;;
    provision) provision "$@" ;;
    snapshot) snapshot "$@" ;;
    revert) revert "$@" ;;
    up) image --missing; create; provision; snapshot clean; say "The lab is built:"; status ;;
    spike) spike "$@" ;;
    ssas-reset) ssas_reset "$@" ;;
    ssas-check) ssas_check "$@" ;;
    ssas-suite) ssas_suite "$@" ;;
    start) start "$@" ;;
    stop) stop "$@" ;;
    status) status ;;
    console) [[ -n "${1:-}" ]] || die "console needs a VM's name"; virt-viewer --connect "$LIBVIRT_URI" --attach "$1" ;;
    credentials) say "$LAB_DIR/secrets.yml:"; cat "$LAB_DIR/secrets.yml" ;;
    ansible) run_ansible ansible "$@" ;;
    print)
        case "${1:-}" in
            network) network_xml ;;
            vm) [[ -n "${2:-}" ]] || die "print vm needs a VM's name from lab.conf"
                [[ -n "${VM_IMAGE[$2]:-}" ]] || die "lab.conf has no VM named '$2'"
                vm_xml "$2" "$POOL_PATH/$2.qcow2" ;;
            inventory) inventory_yaml ;;
            settings) for name in "${VM_NAMES[@]}"; do printf '%s: %s %s, %s cpus, %s MB, %s GB, %s, %s, %s\n' "$name" "${VM_IMAGE[$name]}" "${VM_ROLE[$name]}" \
                "${VM_CPUS[$name]}" "${VM_MEMORY[$name]}" "${VM_DISK[$name]}" "$(vm_ip "$name")" "${VM_CPU_MODE[$name]}" "${VM_FEATURES[$name]}"; done ;;
            *) die "print takes network, vm NAME, inventory or settings" ;;
        esac ;;
    destroy) destroy "$@" ;;
    *) die "unknown command '$command'; run lab.sh with no command for the list" ;;
esac
