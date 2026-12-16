# One generalized Windows Server 2025 image for the test-domain lab, built with QEMU/KVM from the evaluation ISO. `edition` chooses Server Core
# or Desktop Experience; every VM of that kind starts from the image as a qcow2 overlay. lab.sh runs it (`lab.sh image core|desktop`) and stages
# `cd_dir`: a folder `lab` with the virtio drivers, their installers and the guest scripts, which becomes a CD beside the Windows ISO.
#
# The build: Windows Setup reads autounattend.xml from the CD, installs on a virtio disk, signs in once and turns on WinRM for Packer; Packer
# installs the virtio guest tools and the QEMU guest agent, then Windows updates, then sysprep generalizes the image with clone-unattend.xml and
# shuts it down.

packer {
  required_version = ">= 1.11.0"
  required_plugins {
    qemu = {
      source  = "github.com/hashicorp/qemu"
      version = ">= 1.1.0"
    }
  }
}

variable "edition" {
  type        = string
  description = "core (Server Core) or desktop (Desktop Experience)."
  validation {
    condition     = contains(["core", "desktop"], var.edition)
    error_message = "The edition is core or desktop."
  }
}

variable "image_index" {
  type        = number
  description = "The install image's index in the ISO's install.wim."
}

variable "iso_path" {
  type = string
}

variable "iso_checksum" {
  type        = string
  description = "sha256:<hash>, or none."
  default     = "none"
}

variable "cd_dir" {
  type        = string
  description = "The folder lab.sh staged; its folder `lab` goes on the CD."
}

variable "output_dir" {
  type = string
}

variable "image_name" {
  type = string
}

variable "admin_password" {
  type      = string
  sensitive = true
}

variable "windows_updates" {
  type    = bool
  default = true
}

variable "cpus" {
  type    = number
  default = 4
}

variable "memory_mb" {
  type    = number
  default = 8192
}

variable "disk_gb" {
  type    = number
  default = 80
}

variable "headless" {
  type    = bool
  default = true
}

locals {
  # Windows Setup reads its drivers from the CD; its letter depends on the order the drives come up in.
  driver_paths = flatten([
    for letter in ["D", "E", "F", "G", "H"] : [
      for driver in ["viostor", "NetKVM"] : "${letter}:\\lab\\drivers\\${driver}"
    ]
  ])
  unattend_vars = {
    admin_password = var.admin_password
    image_index    = var.image_index
    driver_paths   = local.driver_paths
  }
}

source "qemu" "windows" {
  iso_url      = var.iso_path
  iso_checksum = var.iso_checksum

  accelerator  = "kvm"
  machine_type = "q35"
  cpus         = var.cpus
  memory       = var.memory_mb
  qemuargs     = [["-cpu", "host"]]
  headless     = var.headless

  disk_size          = "${var.disk_gb}G"
  disk_interface     = "virtio"
  disk_discard       = "unmap"
  disk_detect_zeroes = "unmap"
  disk_cache         = "unsafe"
  format             = "qcow2"
  net_device         = "virtio-net"

  cd_label = "LAB"
  cd_files = ["${var.cd_dir}/lab"]
  cd_content = {
    "autounattend.xml"   = templatefile("${abspath(path.root)}/autounattend.xml.pkrtpl", local.unattend_vars)
    "clone-unattend.xml" = templatefile("${abspath(path.root)}/clone-unattend.xml.pkrtpl", local.unattend_vars)
  }

  communicator   = "winrm"
  winrm_username = "Administrator"
  winrm_password = var.admin_password
  winrm_timeout  = "2h"

  shutdown_command = "powershell -NoProfile -ExecutionPolicy Bypass -File C:\\lab\\generalize.ps1"
  shutdown_timeout = "30m"

  output_directory = var.output_dir
  vm_name          = var.image_name
}

build {
  sources = ["source.qemu.windows"]

  # The virtio guest tools reinstall the network driver, which drops the WinRM connection of the command that runs the installer, so Packer
  # waits for an answer that never comes. The installers run as a scheduled task and the command returns at once; the restart after a
  # pause lets them finish and reconnects Packer, and the last step fails the build when either is missing.
  provisioner "powershell" {
    inline = [
      "schtasks.exe /Create /TN LabGuestTools /SC ONCE /ST 00:00 /RU SYSTEM /RL HIGHEST /F /TR \"powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\\lab\\install-guest-tools.ps1\"",
      "schtasks.exe /Run /TN LabGuestTools",
    ]
  }

  provisioner "windows-restart" {
    pause_before    = "4m"
    restart_timeout = "30m"
  }

  provisioner "powershell" {
    inline = [
      "$agent = Get-Service | Where-Object { $_.Name -match 'qemu' -or $_.DisplayName -match 'qemu|guest agent' }",
      "$agent | Format-Table Name, DisplayName, Status | Out-String",
      "Get-Content C:\\lab\\guest-tools.log -ErrorAction SilentlyContinue",
      "if (-not $agent) { throw 'The QEMU guest agent is not installed.' }",
    ]
  }

  # Windows Update refuses a remote session, so the script runs as a scheduled task (elevated_user). Three rounds with a restart after each
  # cover the updates that only appear once others are in.
  provisioner "powershell" {
    elevated_user     = "Administrator"
    elevated_password = var.admin_password
    inline            = ["& C:\\lab\\windows-update.ps1 -Enabled ${var.windows_updates}"]
  }

  provisioner "windows-restart" {
    restart_timeout = "1h"
  }

  provisioner "powershell" {
    elevated_user     = "Administrator"
    elevated_password = var.admin_password
    inline            = ["& C:\\lab\\windows-update.ps1 -Enabled ${var.windows_updates}"]
  }

  provisioner "windows-restart" {
    restart_timeout = "1h"
  }

  provisioner "powershell" {
    elevated_user     = "Administrator"
    elevated_password = var.admin_password
    inline            = ["& C:\\lab\\windows-update.ps1 -Enabled ${var.windows_updates}"]
  }

  provisioner "windows-restart" {
    restart_timeout = "1h"
  }
}
