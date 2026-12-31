# UniDNS PC

**0.3.0-alpha · Windows 11 x64 · English and Russian**

UniDNS PC sends Windows DNS requests on the primary Wi-Fi or Ethernet adapter to a single queue of Smart DNS providers over TLS. The portable download contains one executable. You do not need a VPN client, a subscription, a configuration file or a separate .NET installation.

## Start

1. Download **UniDNS-PC-win-x64** from a successful [Windows build](https://github.com/alekkseir/UniDNS-PC/actions/workflows/windows.yml), extract **UniDNS-PC.exe** and run it. This alpha build is unsigned. Review the source and verify the download before approving elevation.
2. Select **EN** or **RU**. Review **DNS servers** and keep only providers you trust. They can see all names sent to them and may return proxy addresses for some sites.
3. Choose **Connection → Connect**, confirm the queue and approve the Windows prompt. Only the helper that updates adapter DNS needs elevated privileges. Use an account that can approve elevation under the same Windows identity.
4. Check **Active server** and open the site in your browser. **Check sites** reports HTTP responses for ChatGPT, Claude and Gemini. It cannot verify sign-in, send a chat message or determine account eligibility.
5. **Disconnect** restores the original adapter settings. Closing the window while connected hides the app in the system tray. Double-click its icon to reopen or use **Exit** to disconnect and quit.

### Upgrading from 0.1 or 0.2

Disconnect and exit the old app before replacing the EXE. If you used VPN mode, deactivate any remaining UniDNS tunnel in WireGuard. Version 0.3 does not manage or uninstall WireGuard, its profiles or its services. The old source remains in Git history.

The first run reads the old language and DNS list. A saved GeoHide entry moves to the front during migration. An absent or empty legacy list gets the four defaults below. Subsequent changes, including an intentionally empty queue, are saved in `%LOCALAPPDATA%\UniDNS-PC\smart-dns.json`. Legacy preferences are left untouched.

## How switching works

The initial order is `dns.geohide.ru`, `dns.malw.link`, `dns.dns-ai.ru`, then `d.webshiftvpn.ru`. These are third-party services. Availability and the sites they support vary by network and location.

- UniDNS checks for a usable DNS response to `example.com` before pointing the adapter at the local listener. If the first choice fails, the remaining health checks run in parallel. The earliest working entry in queue order wins.
- Every domain uses the same active server. Failed exchanges trigger retries in queue order with per-server cooldowns. The queue wraps around. A working backup stays selected until it fails, you reconnect or the network changes. A valid negative DNS answer, HTTP 403 or app-level error does not by itself mark a DNS provider as offline.
- After an outage is confirmed, the helper restores your original automatic or static Windows DNS. Ordinary DNS may be unencrypted. UniDNS retries after approximately 5, 10, 20, 30 and then 60 seconds. It requires two successful rounds before resuming.
- Under **DNS servers**, disconnect to reorder or remove providers. Removal asks for confirmation. **Test & add** validates a DNS-over-TLS hostname and its TLS response on TCP port 853. The queue accepts up to eight hosts. Shortcuts only fill the input field.
- **Check sites** uses the active server while connected and tests the saved queue when disconnected. It uses independent HTTPS HEAD requests without cookies or redirects. The displayed server and HTTP status describe those checks only.

## Scope and troubleshooting

UniDNS changes DNS resolution. It does not create a VPN tunnel or change the public IP of the whole computer. A Smart DNS provider may route selected connections through its own infrastructure. IP restrictions, traffic filtering and account restrictions can still apply.

- The listener uses UDP and TCP port 53 on IPv4 loopback and, when available, IPv6 loopback. A port conflict stops startup before adapter changes. Windows displays `127.0.0.1` and, where applicable, `::1`. The external provider appears inside UniDNS.
- The primary adapter is selected by the IPv4 route to 1.1.1.1. IPv6-only networks and split DNS for private networks are outside this release. Additional adapters, enterprise policies, VPNs and browsers with custom encrypted DNS can bypass the listener. If the request count stays flat, check the browser's DNS provider and restart the browser to clear old connections.
- Cloudflare and Google DNS over HTTPS are used only to look up Smart DNS provider hostnames without recursion. Website lookups from Windows go to the configured Smart DNS queue while active. If both bootstrap services or port 853 are unreachable, UniDNS may stay on Windows DNS.
- The proxy reuses TLS connections, coalesces identical requests and caches up to 256 positive address replies with a maximum age of five minutes, respecting shorter DNS TTLs. Changing networks resets this state.
- The helper saves prior DNS overrides under `HKLM\SOFTWARE\UniDNS-PC\Recovery` before applying changes. It rolls back partial changes and restores on disconnect, app exit or lost contact. Externally changed values are preserved. After a power loss or a recovery error, reopen UniDNS and use **Restore DNS**. Reconnect any missing adapter first. As a manual fallback, restore the original DNS assignment for each affected adapter in Windows network settings.
- **Diagnostics → Record** keeps up to 2,500 events in memory for up to ten minutes. Domain names are hidden by default. Mark the problem, stop recording and save a TXT file before exiting. Review it before sharing. No logs are uploaded automatically.

## Development

With the .NET 10 SDK, run the following in the repository root.

```powershell
dotnet run --project Tests -c Release
dotnet publish Desktop -c Release -o artifacts
```

The offline suite exercises DNS validation, a simulated adapter store, queue selection, recovery, cache isolation, concurrency and real UDP/TCP loopback sockets. The Windows workflow opens each page in both languages and tests adapter changes with a synthetic DNS name on a disposable GitHub-hosted runner. A separate informational check queries the default providers for `example.com` from the runner. Its results cannot predict availability on your network.
