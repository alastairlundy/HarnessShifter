# Install

## MSI installer (Windows)

| Architecture | Installer |
|--------------|-----------|
| Windows x64 | `harness-shifter-win-x64.msi` |
| Windows ARM64 | `harness-shifter-win-arm64.msi` |

Download the one for your architecture from [GitHub Releases](https://github.com/alastairlundy/HarnessShifter/releases) and run it. It defaults to per-machine: Program Files, with a UAC prompt. To install for the current user's account instead, pass the per-user switch:

```bash
msiexec /i harness-shifter-win-x64.msi ALLUSERS=2 MSIINSTALLPERUSER=1
```

The switch combines with the silent flags too. Put `/quiet /norestart` before it. The interactive installer offers the same per-user or per-machine choice as a scope step. Either mode registers an Add/Remove Programs entry, so uninstalling is the standard Windows uninstall path, and either mode adds the install directory to PATH - the machine PATH for per-machine installs, your user PATH for per-user installs - so `harness-shifter` is callable from a newly opened terminal. Uninstalling removes that entry. The MSI ships unsigned like everything else here, so SmartScreen warns about it exactly as described below.

## CPU requirements (x64)

The x64 binaries are built on .NET 11, whose runtime requires an `x86-64-v2`-capable CPU. That baseline moves past the old SSE2 floor to also guarantee `CX16`, `POPCNT`, `SSE3`, `SSSE3`, `SSE4.1`, and `SSE4.2`. Every x64 chip Intel and AMD still support qualifies; the last chips that don't went out of support around 2013. This applies to the Windows MSI and every x64 archive alike, and ARM64 builds carry no new requirement.

On a CPU or VM without that baseline, `harness-shifter` won't start and prints `The current CPU is missing one or more of the baseline instruction sets.` If your hardware can't run it, use the last release built on .NET 10 instead.

## Archives

Download the archive for your platform from [GitHub Releases](https://github.com/alastairlundy/HarnessShifter/releases):

| Platform | Archive |
|----------|---------|
| Linux x64 | `harness-shifter-linux-x64.tar.gz` |
| Linux ARM64 | `harness-shifter-linux-arm64.tar.gz` |
| Windows x64 | `harness-shifter-win-x64.zip` |
| Windows ARM64 | `harness-shifter-win-arm64.zip` |
| macOS x64 | `harness-shifter-osx-x64.tar.gz` |
| macOS ARM64 | `harness-shifter-osx-arm64.tar.gz` |

Unpack it wherever you like and put the directory on your `PATH`. The binaries are self-contained, so you don't need to install .NET.

Linux also has native packages for both architectures:

| Distro | Package |
|--------|---------|
| Debian / Ubuntu | `harness-shifter-linux-x64.deb`, `harness-shifter-linux-arm64.deb` |
| Fedora / RHEL | `harness-shifter-linux-x64.rpm`, `harness-shifter-linux-arm64.rpm` |

These `.deb` and `.rpm` packages are unsigned. The build pipeline doesn't carry a GPG key, so there's nothing to import and no repository to add. Install the file you downloaded directly, with `dpkg -i harness-shifter-linux-x64.deb` or `rpm -i harness-shifter-linux-x64.rpm` (`dnf install ./<package>` also works). Your package manager will warn about the missing signature; that's expected, and it's why you should only download from the GitHub Releases page above. The plain archives install the same result on every platform and skip that warning entirely.

macOS and Windows have their own checks, though. The build pipeline carries no Apple Developer ID and no Authenticode certificate, so nothing is signed or notarized.

On macOS, Gatekeeper blocks the first launch of a binary that a browser downloaded and shows a "cannot verify" dialog instead. Open System Settings > Privacy & Security, find the blocked launch of `harness-shifter`, and click Open Anyway. After that, the binary launches normally. Downloading with `curl`, or unpacking in a terminal, skips the check, since only browsers mark files for quarantine.

On Windows, SmartScreen shows "Windows protected your PC" on first launch. Click More info, then Run anyway.

Neither prompt means anything is wrong with the binary. It is the same missing signature as above, and both systems ask again for each new release, since every build produces a new binary.

See [Troubleshooting](troubleshooting.md) if an install or first launch still fails.