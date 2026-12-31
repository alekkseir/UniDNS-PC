# UniDNS PC

**0.2.0-alpha · Windows 11 x64 · English and Russian**

UniDNS PC lets you choose between a full-device WireGuard VPN and the previous DNS proxy. VPN is the first tab. Both modes are off on startup and run separately. A remote VPN endpoint provides the exit IP. You can use a free provider account without renting a server.

## Get started with VPN

1. Download **UniDNS-PC-win-x64** from a successful [Windows build](https://github.com/alekkseir/UniDNS-PC/actions/workflows/windows.yml). Exit the older version in the tray before replacing it. Extract the archive and run **UniDNS-PC.exe**. The build includes .NET and is unsigned. Review it before granting administrator access.
2. Install and open [WireGuard for Windows](https://www.wireguard.com/install/) in its default location. Leave the manager running. Disconnect other tunnels. Use a Windows account that can approve elevation under the same identity.
3. For a no-subscription option, sign in with a free [Proton VPN](https://protonvpn.com/free-vpn) account. Under **Downloads → WireGuard configuration**, choose Windows and an available free server, create the profile and download the file. See the [provider guide](https://protonvpn.com/support/wireguard-configurations). You can use a compatible profile from a different trusted provider.
4. In UniDNS choose **VPN → Import .conf** and approve the import. Keep the original file private. It contains a private key. Never send it in chat, attach it to bug reports or commit it to Git.
5. Choose **Connect VPN**. Confirm the selected profile and Windows prompt. Wait for a recent WireGuard handshake and an exit IPv4 address. Try a website in your regular browser. The buttons for ChatGPT, Claude and Gemini open the public websites. A status code alone cannot establish signed-in access.
6. **Disconnect** or **Exit** in the tray stops the tunnel. Closing a connected window minimizes it to the tray. Double-click the icon to reopen. Change EN/RU at any time.

## VPN behavior and recovery

- This mode affects the whole PC. It uses the official [WireGuard service](https://github.com/WireGuard/wireguard-windows/blob/master/docs/enterprise.md). The provider handles routed traffic and DNS. Use trusted providers and HTTPS. Free servers can be congested, unavailable on a given network or rejected by individual sites. WireGuard needs UDP connectivity. Server choice depends on the provider. No particular country, speed, website or account access is guaranteed.
- Import accepts a single peer, an IPv4 interface address with prefix, numeric DNS, an endpoint and a full IPv4 default route, optionally with the IPv6 default route. Scripts, custom routing hooks and split routes are rejected. Up to eight profile references can be saved. Disconnect and select a different profile to change endpoints.
- The guard stages a normalized configuration in the manager's protected directory for encryption by WireGuard. The original download remains under your control. UniDNS saves profile IDs and display names in preferences. **Forget** removes the reference. To delete the underlying profile, remove its matching UniDNS ID in WireGuard. If import is interrupted, check WireGuard for leftover profiles.
- During connection the app periodically requests Cloudflare’s https://1.1.1.1/cdn-cgi/trace through a socket bound to the tunnel IPv4 address to display the exit IP, approximate country and HTTPS time. This diagnostic is independent of the WireGuard handshake. No exit address or key is written to UniDNS diagnostic logs. **Check sites** sends separate HTTPS HEAD requests through the tunnel without cookies or credentials.
- WireGuard can [block other traffic while the full tunnel is up](https://github.com/WireGuard/wireguard-windows/blob/master/docs/netquirk.md). The client waits for reconnection after a missed handshake. It does not silently select a different VPN or DNS provider. If you need ordinary internet back, disconnect. Direct traffic may resume whenever the tunnel stops, including after an error. This app has no permanent kill switch.
- A separate helper watches the app and removes its own tunnel service on normal shutdown or lost contact. It sets manual startup after installation. After an interrupted start or unexpected shutdown, use **Recover VPN** on the VPN tab. If that fails, deactivate the corresponding UniDNS tunnel in WireGuard. Never use **Restore DNS** as a VPN disconnect button.

## Optional DNS mode

This mode runs a local DNS proxy without changing your public IP. It monitors the primary Wi-Fi or Ethernet connection, retries failed resolvers and restores the adapter's previous DNS settings during a confirmed outage. A Smart DNS provider can return a proxy address for selected destinations.

1. Open **DNS servers** to choose Cloudflare or Google independently for Wi-Fi and Ethernet. The other public provider serves as backup. Smart DNS is optional and starts empty.
2. Choose **DNS mode → Connect**. The window runs as your user. Windows requests administrator approval for a separate helper that applies and restores DNS. Use an account that can approve elevation under the same Windows identity.
3. Wait for **DNS is active**. The taskbar notification area contains the UniDNS icon. Minimizing or closing the window while connected leaves DNS active. Double-click the icon to reopen. **Disconnect** restores DNS. **Exit** in the tray restores DNS and quits.
4. Switch **EN / RU** at any time. Disconnect before editing the server list. Changes are saved automatically in `%LOCALAPPDATA%\UniDNS-PC\preferences.json`. The app does not import server settings from the Android app.

## Smart DNS

On **DNS servers**, choose a shortcut or enter a DNS-over-TLS hostname. **Test & add** checks the hostname, TLS certificate on port 853 and a public IPv4 response for `example.com`. Successful checks append a host to the queue. The list supports eight hosts, manual testing, moving a host up and removal with confirmation. Shortcuts are third-party addresses. Their presence does not verify reliability, service access or privacy. Use only providers you trust.

| Query | First choice |
| --- | --- |
| Ordinary site | Selected public DNS over HTTPS |
| ChatGPT and Claude | Smart DNS queue if configured |
| Gemini | Pinned host or Smart DNS queue |
| Other sites in extended mode | Pinned host |
| Health checks | Both public providers, using only `example.com` |

Smart DNS includes the listed domains and their subdomains. ChatGPT uses `chatgpt.com`, `openai.com`, `oaistatic.com` and `oaiusercontent.com`. Claude uses `claude.ai`, `claude.com` and `anthropic.com`. Gemini uses `gemini.google.com`. The optional API switch also covers five exact Google hostnames under `googleapis.com` — `robinfrontend-pa`, `proactivebackend-pa`, `assistant-s3-pa`, `assistantfrontend-pa` and `generativelanguage`. Other Google apps may share these endpoints.

A pinned provider skips the other Smart DNS servers for Gemini. If it fails, UniDNS tries public DNS. **Extended mode** requires a pin and explicit confirmation. It shares unrelated DNS lookups with that host too. Removing the pin clears extended mode. The **Check sites** button makes independent HTTPS HEAD requests to the three public sites through the configured rules without credentials, redirects or response bodies. A DNS response, HTTP status or redirect cannot tell you whether a chat or signed-in account will work. HTTP errors do not trigger DNS failover.

## DNS recovery and privacy

- The app exclusively binds UDP and TCP port 53 on IPv4 loopback and, when available, IPv6 loopback. A port conflict stops startup before adapter changes. Windows can still use other interfaces, browser DNS over HTTPS, VPN settings or enterprise rules. Use this alpha on personal networks. It has no split DNS for private corporate names, routers or printers.
- UniDNS follows the Windows IPv4 route to 1.1.1.1 and requires an Ethernet or Wi-Fi adapter with a gateway. Only that adapter's DNS is changed to `127.0.0.1` and, when applicable, `::1`. The public upstream HTTPS connections use built-in IPv4 addresses. Smart DNS hostnames are resolved over public HTTPS to avoid recursive lookups. IPv6-only networks are outside this release.
- The helper saves static DNS overrides or automatic mode separately for each adapter and address family under `HKLM\SOFTWARE\UniDNS-PC\Recovery` before changing anything. It verifies writes, rolls back partial changes, and skips values changed externally. It attempts restoration on disconnect, loss of contact with the desktop process or heartbeat timeout.
- If Windows lost power, the helper was killed, or the app reports a recovery problem, reopen the same executable and click **Restore DNS**. This only replays pending changes. If an adapter is missing, reconnect it and retry. As a manual fallback, open **Settings → Network & internet → Wi-Fi or Ethernet → DNS server assignment → Edit**. Restore **Automatic (DHCP)** if that was your original setting, or re-enter your original static addresses. Check both IP families.
- Requests use a bounded queue. Simultaneous identical questions can share an exchange. A 256-entry memory cache isolates providers and ages positive A/AAAA answers by their TTL, capped at five minutes. It is discarded on network changes. Failed endpoints pause for 5 seconds to 5 minutes per group. A recently successful alternative can take temporary priority after repeated failures. New Smart DNS retries stop after six seconds and extra public retries after nine seconds. In-flight requests can take longer.
- During an outage, UniDNS releases adapter settings after confirming failures. Windows DNS may then be unencrypted. Checks back off approximately 5, 10, 20, 30 and 60 seconds. Two consecutive successful rounds are needed to resume. Network changes restart the resolver session. No service is installed at boot.
- **Diagnostics** shows session statistics and resolver results. **Record** starts a ten-minute memory-only log with up to 2,500 events. Names are hidden by default. Including domain names can expose browsing and background activity. Mark a problem, stop recording, choose **Save TXT** and review the file before sharing. Nothing is uploaded automatically. A new recording, **Clear** or exiting discards the in-memory log.

## Development

Use the .NET 10 SDK. The desktop project targets WPF and publishes a self-contained win-x64 executable. Build and run the offline tests from the repository root.

```powershell
dotnet run --project Tests -c Release
dotnet publish Desktop -c Release -o artifacts
```

The tests validate VPN profile parsing, routes and handshake age. A separate Windows job imports a synthetic profile with the official manager on a disposable runner without activating a tunnel. DNS tests use fake resolvers, a simulated adapter store and real local UDP/TCP sockets on an ephemeral port. The Windows workflow runs the published executable with `--ui-test` to open all four screens in both languages without changing Windows DNS.

For a real-device test, note the original DNS configuration, connect, check an ordinary site and the three AI services, disconnect and verify restoration. Repeat after a Wi-Fi/Ethernet handover and after sleep. Do not rely on an alpha build as your only recovery method.
