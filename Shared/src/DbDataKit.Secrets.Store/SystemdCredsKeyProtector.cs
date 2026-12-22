using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DbDataKit.Secrets.Store;

/// <summary>
/// Key protection kind 5: a data key sealed to the machine's TPM 2.0 by <c>systemd-creds encrypt --with-key=tpm2</c>, and opened by
/// <c>systemd-creds decrypt</c>. The key file holds the credential systemd-creds wrote, so a copy of the disk alone does not open it: the TPM of the
/// machine that sealed it must unseal it. The credential carries its name, which the decrypt checks, so a credential made for another purpose is not
/// taken for this key. Linux only, run as root (systemd-creds reads the TPM as root).
/// Design: docs/host-service.md#the-master-key-sealed-to-the-tpm
/// </summary>
public sealed class SystemdCredsKeyProtector : IKeyProtector
{
    public const byte KindValue = 5;

    /// <summary>The program, found on the PATH.</summary>
    public const string DefaultProgram = "systemd-creds";

    /// <summary>The TPM's resource manager, the device systemd-creds opens to seal and open a credential.</summary>
    public const string DefaultTpmDevice = "/dev/tpmrm0";

    // the bits of `systemd-creds has-tpm2`'s exit code, each one a part that is missing
    private const int NoFirmware = 1, NoDriver = 2, NoSubsystem = 8;

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly string program;
    private readonly string name;
    private readonly string tpmDevice;

    /// <param name="name">The credential's name, written into it at the seal and checked at the unseal.</param>
    /// <param name="program">The systemd-creds program; a test gives a fake one.</param>
    /// <param name="tpmDevice">The TPM's device; a test gives a file of its own.</param>
    public SystemdCredsKeyProtector(string name, string program = DefaultProgram, string tpmDevice = DefaultTpmDevice)
    {
        this.name = name;
        this.program = program;
        this.tpmDevice = tpmDevice;
    }

    public byte Kind => KindValue;

    public string Description => "a key sealed to this machine's TPM by systemd-creds";

    public byte[] Protect(ReadOnlySpan<byte> key)
    {
        var (code, output, error) = Run(["encrypt", "--with-key=tpm2", "--name=" + name, "-", "-"], key);
        if (code != 0 || output.Length == 0)
            throw new InvalidDataException($"{program} could not seal the key to this machine's TPM (exit code {code}): {error.Trim()}");
        return output;
    }

    public byte[] Unprotect(ReadOnlySpan<byte> blob)
    {
        var (code, output, error) = Run(["decrypt", "--name=" + name, "-", "-"], blob);
        if (code != 0)
            throw new InvalidDataException($"{program} could not open the key with this machine's TPM (exit code {code}): {error.Trim()}. A key sealed on another machine, " +
                "or before the TPM was cleared, opens only from its export (`key import`).");
        return output;
    }

    /// <summary>
    /// Whether systemd-creds can seal to a TPM 2.0 on this machine (<c>systemd-creds has-tpm2</c>), and what it said; false also when the program
    /// cannot be run. Its exit code is a mask of what is missing: 1 the firmware's use of the TPM, 2 the kernel's driver, 4 systemd's support, 8 the
    /// kernel's TPM subsystem, 16 the TPM libraries. A seal needs all but the firmware's; a TPM the firmware did not measure into (a virtual
    /// machine's, often) still seals. In a container, systemd-creds does not look at the kernel's driver and subsystem and reports both missing,
    /// while an explicit seal to the TPM (<c>--with-key=tpm2</c>) still opens the device: when exactly those two are missing, the device given to
    /// the container stands for them.
    /// </summary>
    public (bool Has, string Said) HasTpm()
    {
        try
        {
            var (code, output, error) = Run(["has-tpm2"], []);
            var said = (Encoding.UTF8.GetString(output) + " " + error).Trim().ReplaceLineEndings(", ");
            var has = (code & ~NoFirmware) == 0
                || ((code & ~NoFirmware) == (NoDriver | NoSubsystem) && File.Exists(tpmDevice));
            return (has, said);
        }
        catch (IOException e)
        {
            return (false, e.Message);
        }
    }

    // runs the program with `input` on its standard input and returns its exit code, its standard output's bytes and its standard error
    private (int Code, byte[] Output, string Error) Run(IReadOnlyList<string> arguments, ReadOnlySpan<byte> input)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new IOException($"{program} did not start.");
        }
        catch (Win32Exception e)
        {
            throw new IOException($"{program} cannot be run ({e.Message}); the setting that seals the key to the TPM needs systemd 250 or later.", e);
        }
        using (process)
        {
            var output = new MemoryStream();
            var reading = process.StandardOutput.BaseStream.CopyToAsync(output);
            var error = process.StandardError.ReadToEndAsync();
            try
            {
                process.StandardInput.BaseStream.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // the program ended before it read everything; its exit code and its error say why
            }
            if (!process.WaitForExit(Wait))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new IOException($"{program} {arguments[0]} did not end within {Wait.TotalSeconds:0} seconds.");
            }
            reading.GetAwaiter().GetResult();
            return (process.ExitCode, output.ToArray(), error.GetAwaiter().GetResult());
        }
    }
}
