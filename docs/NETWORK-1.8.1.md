> Historical documentation only: v1.8.2.1 removed the elevated adapter broker and cleanup UI. Do not run the previous application to clean up adapters.

# Temporary Hyper-V adapter — 1.8.1.0

## Start and stop

1. Open **Advanced → Network Path Diagnostics → Temporary Hyper-V adapter**.
2. Enter the exact name of an already configured **External** Hyper-V switch.
3. Choose **Create temporary adapter** and approve the Windows UAC prompt.
4. Re-run **Scan source addresses** after Windows has completed address configuration.
5. Choose **Remove current adapter** to stop early. Normal MS-SFTP process exit also signals the elevated helper to remove the adapter. Closing the main window to the notification area keeps the process and adapter alive.

To list eligible switches in PowerShell, run `Get-VMSwitch -SwitchType External | Select-Object -ExpandProperty Name`. Hyper-V and its management PowerShell module must be installed, and the account must be allowed to manage Hyper-V. If enumeration succeeds before elevation and no matching External switch exists, adapter creation stops without requesting UAC. If unprivileged enumeration is unavailable, the elevated helper performs the same check before creating an adapter. Internal switches (including Default Switch) are not supported. Normal transfers do not require this feature. Once an empty External switch list is confirmed, adapter creation is disabled for the session. If a configured switch was not found, only that name is blocked. Scan source addresses to clear the result and allow a fresh check.

## Cleanup and safety

The elevated helper creates one Management OS vNIC with a generated `MS-SFTP-{GUID}` name on the selected existing switch. It records the switch name and MAC address, sets IPv4 and IPv6 interface metrics to 4096, and disables DNS name registration on that interface. It removes an adapter only when the generated name, switch and MAC all match the recorded lease.

If the app or Windows stops unexpectedly, the lease remains under `%LOCALAPPDATA%\MS-SFTP\network-adapters`. On the next launch, Advanced settings offers **Clean up stale adapter**. Cleanup asks for UAC again and only targets the exact saved identity. If the adapter identity no longer matches, it is left untouched for manual inspection.

The vNIC can receive addresses and routes according to the external switch and upstream DHCP/Router Advertisement behavior. The interface metric reduces its general route preference but does not block Windows from receiving routes. This feature does not guarantee SLAAC, a delegated public prefix, an independent public IPv6 address, or a different WAN source. It does not modify the existing vSwitch or physical NIC configuration.

## Current boundary

The existing source-address inventory can display newly assigned addresses after the adapter appears. MS-SFTP's SFTP worker sockets are not yet bound to the vNIC, so transfers still use normal Windows routing. A visible address alone is not evidence that an SFTP connection exits through that path.
