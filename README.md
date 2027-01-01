# UniDNS PC

**0.4.0-alpha · Windows 11 x64 · English and Russian**

UniDNS PC sends Windows DNS requests on the primary Wi-Fi or Ethernet adapter to a configurable queue of Smart DNS providers over TLS by default. The portable download contains one executable. You do not need a VPN client, a subscription, a configuration file or a separate .NET installation.

## Where to find things

- **Home** shows the connection, active DNS and three website checks. Select a result to see the reason, response time, DNS and HTTPS details, and a retry. If a recent result was better for that website, you can switch the shared server. A Gemini pin is respected.
- **DNS servers** compares results side by side. Select a response to inspect it. A highlighted server name selects that DNS while connected. Edit the queue below the comparison.
- **Diagnostics** shows session statistics, up to 20 recent DNS changes on the current network, the reason for each change and optional log export.
- **Settings** includes routing, Gemini preferences, startup and website check intervals. While disconnected, choose active / full comparisons every 1 / 3, 2 / 5 (default) or 5 / 15 minutes.

## Start

1. Download **UniDNS-PC-win-x64** from a successful [Windows build](https://github.com/alekkseir/UniDNS-PC/actions/workflows/windows.yml), extract **UniDNS-PC.exe** and run it. This alpha build is unsigned. Review the source and verify the download before approving elevation.
2. Select **EN** or **RU**. Use **Light theme** or **Dark theme** in the sidebar. Both settings persist without reconnecting. Review **DNS servers** and keep only providers you trust. They can see all names sent to them and may return proxy addresses for some sites.
3. Choose **Home → Connect**, confirm the queue and approve the Windows prompt. Only the helper that updates adapter DNS needs elevated privileges. Use an account that can approve elevation under the same Windows identity.
4. Check the server name on **Home** and open the site in your browser. **Refresh** compares ChatGPT, Claude and Gemini across the queue. While connected, this can change the active DNS for the whole adapter. Before connection, it only previews the results.
5. **Disconnect** restores the original adapter settings. Closing the window while connected hides the app in the system tray. Double-click its icon to reopen or use **Exit** to disconnect and quit.

## Start with Windows

1. Extract **UniDNS-PC.exe** to a folder where you plan to keep it. Open **Settings** and check **Start with Windows**. This optional setting starts UniDNS in the system tray when the current user signs in. It leaves DNS unchanged. Double-click the tray icon to open the dashboard.
2. To start a DNS session too, select **Connect on sign-in** and confirm the provider notice. This uses the latest saved DNS settings. Windows may ask for administrator approval at sign-in. Declining leaves the adapter unchanged. Missing settings or a pending recovery prevent automatic connection.
3. Clear **Start with Windows** to remove both startup options. This does not disconnect an active session. Use **Exit** in the tray to quit. Before moving or deleting the portable EXE, turn off startup. If you already moved it, open the new copy and enable startup again to update the path.

Both settings default to off. Startup uses one per-user `UniDNS-PC` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. If Windows has disabled the entry, review **Settings → Apps → Startup**. The app does not change Windows policy or bypass elevation.

## DNS routing

- The default shared queue applies to the whole adapter. Existing settings keep this behavior.
- Under **Settings**, enable **Smart DNS for AI only** for selective routing. The queue handles ChatGPT, OpenAI, Claude, Anthropic, Gemini and their supported asset domains. Other names and failed AI lookups use Google or Cloudflare DNS over HTTPS. Choose their order separately for Wi-Fi and Ethernet. An empty queue in this mode compares the two public providers instead.
- AI domain rules match the exact names and subdomains of `chatgpt.com`, `openai.com`, `oaistatic.com`, `oaiusercontent.com`, `claude.ai`, `claude.com`, `anthropic.com` and `gemini.google.com`. Gemini also includes five exact Google API hosts (Robin, proactive backend, Assistant S3, Assistant frontend and generative language). Other Google apps may share these names.
- **DNS for Gemini** can pin the Gemini website and API lookups to one queue member. This excludes Gemini from shared scoring and tests its page only through the pin. A failed pinned query uses public fallback in selective mode. In all-domain mode it fails instead of contacting another provider. Removing the host clears the pin.
- **DNS test** checks the three website names on each eligible provider without HTTPS page requests or changing priorities. A dash means Gemini is pinned elsewhere.

## Website performance

**Automatic DNS selection** is on by default. To avoid periodic site checks, turn it off on Home. The DNS health checks still run. Provider choice applies to the current session. Your saved provider order stays intact.

- On connection with automatic checks enabled, or when you press **Refresh**, UniDNS requests IPv4 records for the three sites from each configured provider. It sends an HTTPS GET to a public address returned by that provider. Each site has four seconds including DNS. Up to four providers are tested at once.
- The check reads up to 128 KiB of decompressed HTML per page in memory. It uses no cookies or credentials, follows no redirects and runs no scripts. Neither page contents nor redirect targets are saved. Diagnostics include the HTTP code, timing and a short result such as `region`, `redirect`, `blocked` or `empty`.
- A candidate page must return HTTP 200 with some HTML text and no recognized restriction, challenge or error message. The check looks for common English and Russian messages. Redirects (including login redirects), empty 204 replies and fast denials give no credit. Hover over a cell for the HTTP code and separate DNS and HTTPS times.
- UniDNS ranks providers by candidate page count, then by the number under 2.5 seconds, then by the total time for candidate pages only. A speed-only switch requires both 500 ms and 20% aggregate improvement. If no provider has a candidate, the current DNS stays active.
- By default, the active server and any distinct Gemini pin refresh every two minutes. All servers refresh every five minutes. The dashboard counts down to the next check and full comparison. Each row shows its own local completion time. Timings are approximate. Zero candidate pages trigger a full comparison immediately. A partial failure or slowdown triggers one after two consecutive rounds. Other rows retain their previous results between full checks. Backups without any candidate pages are tried last during DNS failover.
- **Manual choice**. While connected, click a highlighted provider name in the results table to use it for the shared queue. Providers need at least one HTTP reply to be selectable. Automatic site checks pause until **Refresh**, a new session or a DNS failover. DNS health checks and recovery keep running. This does not reorder the saved queue.
- On a switch, UniDNS clears its answer cache and asks Windows to flush its resolver cache. Already open connections and browser caches may still use the old route. Reopen the site if necessary.
- Checks measure the response to a short request. They cannot verify account access, throughput, streaming quality or whether a model will answer. A restriction rendered by JavaScript, shown after sign-in or outside the sampled text can go undetected. A login redirect or a challenge may also work in your browser despite a failed probe.

### Upgrading

Your DNS queue and language carry over. Disconnect and exit the old app before replacing the EXE. If you used VPN mode, deactivate any remaining UniDNS tunnel in WireGuard. Version 0.3 does not manage or uninstall WireGuard, its profiles or its services. The old source remains in Git history.

The first run reads the old language and DNS list. A saved GeoHide entry moves to the front during migration. An absent or empty legacy list gets the four defaults below. Subsequent changes, including an intentionally empty queue, are saved in `%LOCALAPPDATA%\UniDNS-PC\smart-dns.json`. Legacy preferences are left untouched.

## How switching works

The initial order is `dns.geohide.ru`, `dns.malw.link`, `dns.dns-ai.ru`, then `d.webshiftvpn.ru`. These are third-party services. Availability and the sites they support vary by network and location.

- UniDNS checks for a usable DNS response to `example.com` before pointing the adapter at the local listener. If the first choice fails, the remaining health checks run in parallel. The first available backup in the effective order wins.
- By default all domains share the active server. Failed exchanges trigger retries in queue order with per-server cooldowns. The queue wraps around. A failed device request can use a backup for that query. Switching the entire adapter requires an independent health check, better site results or manual selection. An isolated error on an HTTPS record (DNS type 65) does not trigger a global switch. A valid negative DNS answer, HTTP 403 or app-level error does not by itself mark a DNS provider as offline.
- After an outage is confirmed, the helper restores your original automatic or static Windows DNS. Ordinary DNS may be unencrypted. UniDNS retries after approximately 5, 10, 20, 30 and then 60 seconds. It requires two successful rounds before resuming.
- Under **DNS servers**, disconnect to reorder or remove providers. Removal asks for confirmation. **Test & add** validates a DNS-over-TLS hostname and its TLS response on TCP port 853. The queue accepts up to eight hosts. Shortcuts only fill the input field.

## Scope and troubleshooting

UniDNS changes DNS resolution. It does not create a VPN tunnel or change the public IP of the whole computer. A Smart DNS provider may route selected connections through its own infrastructure. IP restrictions, traffic filtering and account restrictions can still apply.

- The listener uses UDP and TCP port 53 on IPv4 loopback and, when available, IPv6 loopback. A port conflict stops startup before adapter changes. Windows displays `127.0.0.1` and, where applicable, `::1`. The external provider appears inside UniDNS.
- The primary adapter is selected by the IPv4 route to 1.1.1.1. IPv6-only networks and split DNS for private networks are outside this release. Additional adapters, enterprise policies, VPNs and browsers with custom encrypted DNS can bypass the listener. If the request count stays flat, check the browser's DNS provider and restart the browser to clear old connections.
- In all-domain mode Cloudflare and Google DNS over HTTPS are used only for Smart DNS server bootstrap. Selective mode additionally uses these providers for public lookups. If both bootstrap services or port 853 are unreachable, UniDNS may stay on Windows DNS.
- The proxy reuses TLS connections, coalesces identical requests and caches up to 256 positive address replies with a maximum age of five minutes, respecting shorter DNS TTLs. Changing networks resets this state.
- The helper saves prior DNS overrides under `HKLM\SOFTWARE\UniDNS-PC\Recovery` before applying changes. It rolls back partial changes and restores on disconnect, app exit or lost contact. Externally changed values are preserved. After a power loss or a recovery error, reopen UniDNS and use **Restore DNS**. Reconnect any missing adapter first. As a manual fallback, restore the original DNS assignment for each affected adapter in Windows network settings.
- **Diagnostics → Record** keeps up to 2,500 events in memory for up to ten minutes. Domain names are hidden by default. Mark the problem, stop recording and save a TXT file before exiting. Review it before sharing. No logs are uploaded automatically.

## Development

With the .NET 10 SDK, run the following in the repository root.

```powershell
dotnet run --project Tests -c Release
dotnet publish Desktop -c Release -o artifacts
```

The offline suite exercises DNS validation, a simulated adapter store, queue selection, recovery, cache isolation, concurrency and real UDP/TCP loopback sockets. The Windows workflow opens each page in both languages and themes and tests adapter changes with a synthetic DNS name on a disposable GitHub-hosted runner. A separate informational check queries the default providers for `example.com` from the runner. Its results cannot predict availability on your network.
