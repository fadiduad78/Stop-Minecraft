# Minecraft Time Guardian

Minecraft Time Guardian limits how long one Windows user can play Minecraft Java Edition each day.

## What it does

- Default limit: 90 minutes per day.
- Tracks Minecraft Java, Fabric, Forge, NeoForge, Quilt, Prism/MultiMC, Lunar, and several other launchers.
- Shows warnings before time runs out.
- Closes Minecraft when the limit is reached, then force-closes it after the grace period.
- Lets an administrator add time, block play, reset the allowance, or set permitted hours.
- Stores settings and activity locally under `%ProgramData%\MinecraftTimeGuardian`.

## Requirements

The target computer must be:

- Windows 10 or newer, 64-bit
- .NET Framework 4.8 or newer
- Running with Windows administrator approval during installation

## Build the release

On a Windows development computer:

1. Extract this project.
2. Double-click `Setup-And-Build.cmd`.
3. Wait for the build and tests to finish.
4. Find the finished release at `release\MinecraftTimeGuardian-win-x64.zip`.

The script reads `requirements.json`, downloads the required .NET SDK into the local `.tools` folder, restores dependencies, builds, tests, and packages the release. It does not install anything system-wide.

To build and immediately start the installer, double-click `Build-And-Install.cmd` instead.

## Install on the target PC

1. Copy `MinecraftTimeGuardian-win-x64.zip` to the target PC.
2. Extract it to a normal folder.
3. Right-click `Install.cmd` and choose **Run as administrator**.
4. Choose the Windows account to monitor.
5. Set the Guardian administrator password when the dashboard opens.

After installation, open **Minecraft Time Guardian** from the Start menu to change limits or view activity.

## Important limitation

This is voluntary protection. Anyone with full Windows administrator rights can stop, change, or uninstall the service. Do not give the monitored account administrator rights if you want the limit to remain effective.

To remove it, run `Uninstall.cmd` as administrator. Settings and logs are preserved unless you delete `%ProgramData%\MinecraftTimeGuardian` separately.
