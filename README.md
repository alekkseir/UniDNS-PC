# UniDNS PC

**0.1.0-alpha · Windows 11 x64 · English and Russian**

UniDNS PC runs a local DNS proxy for Windows. It monitors the primary Wi-Fi or Ethernet connection, retries failed resolvers and restores the adapter's previous DNS settings during a confirmed outage. It does not create a VPN tunnel, change your public IP or route all traffic through another country. A Smart DNS provider can return a proxy address for selected destinations.

## Run

1. Download the ZIP from [Windows builds](https://github.com/alekkseir/UniDNS-PC/actions/workflows/windows.yml) or use the supplied portable build. Extract the files to a folder you control and open **UniDNS-PC.exe**. The x64 build includes its .NET runtime. This is an unsigned alpha build. Review the source and verify the download before approving elevation.
2. Open **DNS servers** to choose Cloudflare or Google independently for Wi-Fi and Ethernet. The other public provider serves as backup. Smart DNS is optional and starts empty.
3. Choose **Connection → Connect**. The window runs as your user. Windows requests administrator approval for a separate helper that applies and restores DNS. Use an account that can approve elevation under the same Windows identity.
4. Wait for **DNS is active**. The taskbar notification area contains the UniDNS icon. Minimizing or closing the window while connected leaves DNS active. Double-click the icon to reopen. **Disconnect** restores DNS. **Exit** in the tray restores DNS and quits.
5. Switch **EN / RU** at any time. Disconnect before editing the server list. Changes are saved automatically in `%LOCALAPPDATA%\UniDNS-PC\preferences.json`. The app does not import server settings from the Android app.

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

## Recovery and privacy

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

The tests use fake resolvers, a simulated adapter store and real local UDP/TCP sockets on an ephemeral port. The Windows workflow runs the published executable with `--ui-test` to open all three screens in both languages without changing Windows DNS.

For a real-device test, note the original DNS configuration, connect, check an ordinary site and the three AI services, disconnect and verify restoration. Repeat after a Wi-Fi/Ethernet handover and after sleep. Do not rely on an alpha build as your only recovery method.
