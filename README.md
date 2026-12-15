# Minecraft Time Guardian

Minecraft Time Guardian limits Minecraft Java Edition to **90 minutes (5,400 seconds) per day** by default. The Windows service monitors one existing Windows user. The administrator dashboard can be closed during play. The app uses Windows components and .NET Framework 4.8, and it needs no additional runtime on the target computer.

## Install

1. Extract the complete Windows x64 release to a folder you control. Run **Install.cmd** from that folder and approve the Windows administrator prompt.
2. When the installer displays the existing Windows account, press Enter to select it or enter the account you want to monitor, for example `COMPUTER\Player`. The installer creates the service, its recovery settings, a Start menu shortcut, and protected installation and data directories.
3. Create a Guardian password of at least 12 characters in the dashboard. The configured HTTPS time source can then establish the first allowance. If the computer is offline at first setup, sign in and select **Reset today's allowance** to grant it explicitly, or add a smaller amount.
4. At the next sign-in, Windows starts the notification companion for the interactive session. The service can also start it under the monitored user when a warning or graceful close is due.

The installer checks Windows x64, .NET Framework 4.8, Windows Service Control, Windows Script Host, and WMI. It does not install missing components. Windows 10 x64 is the target. The installer also accepts newer x64 Windows clients.

## Use the dashboard

Open **Minecraft Time Guardian** from Start and sign in. The dashboard shows remaining and consumed playtime, the active allowance and session, the detected client, the enforcement decision, and the next reset based on verified time. Administrative sessions expire after 30 minutes.

- **Add time** and **Remove time** offer presets and a custom amount. The dashboard applies changes immediately. A bonus normally expires at the next verified reset.
- **Block now** keeps Minecraft blocked until you unlock it. **Unlock** clears manual and temporary blocks. If the period allowance is exhausted, it also lifts that period's allowance limit until the next verified reset or until you select **Restore restrictions**. Permitted hours still apply.
- **Reset today's allowance** restores the configured allowance and clears additions and deductions. A manual block or active timed restriction still applies.
- **Temporary unlimited** bypasses the ordinary allowance and playing-hours rules for the chosen duration. **Temporary block** prohibits play for the chosen duration. **Restore restrictions** removes the active timed override and any current-period allowance unlock.
- **Settings** lets you set the weekday and weekend allowances, monitored account, fixed UTC offset, reset time, permitted hours, closing grace period, countdown warnings, and enforcement.
- **Activity history** shows session and administrative events and daily, weekly, and monthly totals. **Export CSV** exports daily gameplay totals and the retained activity records.

The service first handles playtime recovery, then the enforcement switch, manual blocks, timed overrides, verified allowance, permitted hours, and remaining time. Weekday and weekend limits are based on the day the allowance period starts. Playing hours can cross midnight. The reset schedule defaults to midnight at UTC+05:00, independent of the Windows time zone. A configured playing-hours schedule requires a recent verified time sample.

## Timing and enforcement

The service uses Windows unbiased interrupt time for awake elapsed time. It counts the union of confirmed game processes. Paused, idle, or minimized gameplay continues to use the allowance. Sleep and hibernation do not. Timed overrides also use awake elapsed time, survive a service restart in the same boot, and expire on a new boot. The boot identifier is a volatile registry value.

While metering gameplay, the service saves a prepaid reservation of up to five seconds. A normal session end or service stop saves actual usage. After a crash, recovery charges any outstanding reservation once. With healthy storage and normal observation, this can conservatively overcharge up to five seconds for that interruption. Process detection and the usual half-second service tick introduce additional boundary delay. Game starts that the service has not yet observed, brief sessions between observations, time while the service is stopped, and the configured closing grace are outside this accounting bound.

The service queries a configurable HTTPS endpoint using certificate validation, a fresh request URL, and an uncached HTTP `Date` response. The default endpoint is `https://www.google.com/generate_204`. A successful sample usually triggers a new check in 15 minutes, sooner at a projected reset when feasible. A failed check retries after about five minutes. Recent verified time is projected with a monotonic clock for up to 30 minutes. Only a fresh, accepted HTTPS sample can automatically grant the next period. Significant local clock and offset changes are logged. A bad Windows clock can make HTTPS certificate validation fail, which leaves the current allowance in effect. The endpoint learns the computer's public network address and ordinary HTTPS request metadata. No passwords, logs, or game details are sent to it.

Offline gameplay continues within the current allowance. An authenticated administrator can grant time or reset the allowance offline. A local program cannot establish the correct calendar date across arbitrary shutdowns without a trusted external time source. An administrator-controlled endpoint must serve a fresh, accurate RFC 1123 `Date` header on successful HTTPS HEAD requests without redirects. The endpoint and the Windows trust store are part of the trust model.

The user gets warnings at 15, 10, 5, and 1 minute, and at 30 and 10 seconds, while those thresholds are crossed. When a running game becomes blocked, it gets the configured grace period, 15 seconds by default. The companion requests normal window closure during the final five seconds. The service terminates any remaining confirmed game process when the grace ends. A new game detected while already blocked gets only a short close attempt and is terminated after about two seconds. Save and Exit before the limit. Forced termination can lose unsaved progress. Guardian does not edit Minecraft installations or worlds.

## Detection and security limits

WMI process events discover standard Java executable names. A 30-second reconciliation scan looks for candidate commands, including some renamed Java binaries whose executable metadata identifies Java. The service verifies process ownership and holds a native process handle so process ID reuse cannot redirect termination. It identifies a client using a known JVM entry point, relevant command-line options or libraries for wrappers, and launcher ancestry where available. Launcher names are display hints. The vanilla, Fabric, Quilt, legacy modded, Forge, NeoForge, Prism/MultiMC wrapper, and certain Lunar signatures are recognized. Other launchers can be recognized when they use those entry points. Heavily customized loaders, Java argument files, opaque wrappers, JAR-only invocations, hidden command lines, and novel client versions can be missed. This user-mode monitor lets an executable start before it can identify and close it.

The service runs under LocalSystem and remains visible in Services and Task Manager. Only Windows administrators and SYSTEM can modify the installed program and data. The dashboard authenticates to the service over a local, access-controlled named pipe and checks its Windows owner before sending credentials. The service uses PBKDF2-HMAC-SHA256 with 600,000 iterations, random per-password salts, constant-time hash comparison, persistent failed-attempt throttling, and expiring user-bound session tokens. Logs are local. Activity rotates across two files, and verified day totals are retained for up to 400 periods. Diagnostic log timestamps follow the Windows clock. Verified allowance periods determine gameplay summaries.

**Anyone with full Windows administrator rights can stop, modify, or uninstall Guardian, alter its trust settings, or change its data.** A shared administrator account therefore provides voluntary enforcement. The application does not change any Windows account's privileges or interfere with Windows management tools.

## Recovery and uninstall

Settings, the allowance ledger, authentication, and history are stored under `%ProgramData%\MinecraftTimeGuardian` as JSON protected with DPAPI under the service identity. State updates use flushed temporary files and atomic replacement with a previous copy. A missing or unreadable allowance ledger blocks confirmed gameplay. The service does not automatically load an older ledger because that could restore spent time.

- To recover forgotten credentials, open the dashboard and select **Windows administrator recovery**. Approve elevation with an authorized Windows administrator. Choose a new Guardian password. This invalidates existing dashboard sessions and preserves the ledger.
- If settings are unreadable, sign in, save valid settings, then select **Recover playtime** to explicitly grant a new allowance. If only the ledger is unreadable, select **Recover playtime** directly. Preserve the protected folder for diagnosis before replacing files. DPAPI-protected backups belong to the original Windows installation and service identity.
- Run **Uninstall.cmd** from the extracted release and approve Windows elevation. The uninstaller stops and removes the service, removes installed binaries, the Start menu shortcut, and the notification startup entry, and preserves protected settings and logs. To stop enforcement temporarily with Windows administrator rights, use **Services** or `sc.exe stop MinecraftGuardianService`. To remove the preserved data permanently after uninstall, delete `%ProgramData%\MinecraftTimeGuardian` from an elevated Windows session.

## Build, test, and package

Build on a development computer with the .NET 8 SDK version in `global.json`. On first restore, the SDK can download the Microsoft .NET Framework reference assemblies from NuGet. Open `MinecraftGuardian.sln` in Visual Studio 2022 with the .NET desktop development tools or use the shell commands below. The .NET 8 target supports the portable tests. The release executables use .NET Framework 4.8.

```text
dotnet build MinecraftGuardian.sln -c Release
dotnet run --project tests/Tests.csproj -c Release --no-build
```

On a Unix development machine with Bash and Zip, run `bash scripts/package.sh` to build, test, and create the Windows release folder and ZIP. On Windows, after building and running the tests, copy the three executables from their respective `src/<project>/bin/Release/net48` directories and `MinecraftGuardian.Core.dll` from `src/Core/bin/Release/net48` into one folder alongside `Install.cmd`, `Uninstall.cmd`, and this README. The executables are unsigned.

The portable test runner exercises simulated gameplay, restart, sleep, clock changes, reservations, corrupted state, password throttling, schedules, reset behavior, and classifier fixtures. A Windows integration run should additionally exercise the installed service, dashboard and recovery prompt, pipe access for standard and elevated users, file and service permissions, actual HTTPS verification, detection and closure of a real Minecraft client alongside unrelated Java processes, interactive warnings, automatic recovery, and uninstall. Use a test world for force-close checks. Windows end-to-end behavior and Windows performance were not measured on the Linux build machine.
