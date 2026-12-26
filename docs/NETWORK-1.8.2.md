# Experimental networking — 1.8.2.0

## Permanent scope

This is an opt-in experimental area, not a formal transfer feature, and must never become a default or automatic transfer route. The normal SFTP/FTP/WebDAV/HTTP engines continue using the existing Windows network configuration. No automatic adapter creation, DNS changes, system proxy changes, routes, metrics, IP address configuration, browser policies or WebRTC/STUN probes.

Since 1.8.2.1 the privileged broker and legacy cleanup entry point are removed entirely. Legacy adapters require manual review outside MS-SFTP. Read-only inspection in an administrator terminal: `Get-VMNetworkAdapter -ManagementOS`. No automatic cleanup or UAC elevation.

## Diagnostics

1. Open Advanced → Network Path Diagnostics. Scan source addresses to read Windows' existing addresses, without external requests.
2. Distinguish preferred global IPv6 (2000::/3), ULA and IPv4; /64 groups are a heuristic, not ISP delegations or WAN identifiers.
3. Connect to a trusted direct SFTP server, then choose TCP path test. The test compares a socket with normal Windows source selection to sockets bound to existing addresses, for the same resolved destination IP and port. No SSH handshake, credentials, payload, public IP lookup or third-party service.
4. A successful TCP connection shows its local source from LocalEndPoint. A distinct source is not necessarily a distinct public address after translation, nor a different WAN. Check peer-side logs. No source address is assigned to a real transfer by this diagnostic.
5. CLI: `MS-SFTP-cli network` or `MS-SFTP-cli network --host server.example --port 2022`. JSON adds `report.defaultRoutes` and `localAddress`. All probes share a 24-connection limit, four concurrent, three-second deadline per TCP connection.

## Wintun research boundary

Wintun is a layer-3 packet interface, not an Ethernet bridge. Merely creating a Wintun adapter cannot make the upstream LAN assign a new public IPv6 address or create another WAN. A genuine routed tunnel would need an authenticated peer, a userspace packet transport and a separately routed IPv6 address/prefix. A future experiment should use no default route, no DNS changes, avoid broad system interception, use only exact destination routes if required, and have explicit teardown. No Wintun DLL or driver is distributed or loaded in 1.8.2.0.

A separate IPv6 IID within the same /64 can be useful for source identification, but does not prove independent WAN access. A bridge or router supplying only one prefix may still expose multiple addresses within that prefix. A physical uplink's bandwidth remains a ceiling.

References: https://www.wintun.net/ ; https://www.rfc-editor.org/rfc/rfc9099.html
