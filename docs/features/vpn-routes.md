# VPN routes with Proton VPN

Jo3ba can run separate userspace WireGuard tunnels through WireProxy and pass their local SOCKS5 addresses to its own yt-dlp processes. It does not change the system VPN, routing, or proxy settings. Different jobs can use different tunnels at the same time.

## Automatic Proton setup (experimental)

Open **Settings → Network → Proton VPN** and click **Automatic Proton setup** on the **Proton VPN servers** row. Jo3ba opens Proton sign-in in a separate browser window with an app-owned profile. Sign in there, including 2FA or CAPTCHA when requested.

**Automatic Proton setup** tries Brave first, then the Windows default browser when it is Chromium-based, then every other installed Edge, Chrome, Opera, Vivaldi, or Chromium browser until one starts. **Open in ▾** lists the supported browsers installed on this computer; pick one to sign in with it (if it cannot start, the others are tried). A browser without Chromium automation, such as Firefox, is never used: setup controls the browser through the Chrome DevTools Protocol, which Firefox no longer provides.

After sign-in, the app:

1. Reads the account's VPN tier, device limit, and every server the plan can use. Secure Core, Tor, and offline servers are left out.
2. Saves that server list in the local database (`VpnServers` table). Running setup again refreshes addresses, keys, scores, and load, and marks servers Proton removed as unavailable. Block marks are kept.
3. Creates **one** persistent WireGuard key on the first run only. Proton lists it under the device name `Make-It-Offline`, the name the app has always used, so existing keys keep working. It is registered without a peer server, like Proton's own apps, so the same key works on every Proton server and the full list costs a single certificate. The key is stored in `vpn/configs/proton-wireguard.key` in the local data folder, never in settings or the database.
4. Creates the pool connections **Proton 1 … Proton N**. N is at most 9 and never more than the plan's device limit, less any other imported servers, so the app never holds more than 9 tunnels open at once.

Each pool connection picks a server from the database when it starts: an available, unblocked server not used by another connection, chosen at random among the 20 best by Proton's score so parallel jobs exit from different IPs. **Countries** limits the choice, for example `US, CA, GB` (GB and UK both mean the United Kingdom); leave it empty for every country.

When YouTube reports an access/IP block, bot check, or rate limit on a pool connection, that server is marked **blocked** in the database and is never picked again; the connection moves to another server. A tunnel or network failure skips the server for 10 minutes, then 30 minutes, then 2 hours if it keeps failing, since outages are usually temporary. A download never goes back to a server it already failed on. When every usable server has failed in the last minutes, the download fails with "Try again later" instead of reusing one. If you change **Countries**, a running connection outside them moves to a server in them before its next download. **Clear blocked servers** removes every block mark. The line under the buttons shows how many servers are usable and how many are blocked.

This feature uses Proton's internal account API, matching the requests made by Proton's open-source web client, but that API is not a stable third-party interface and may change. Proton passwords and browser cookies are not written to Jo3ba settings; the browser controls its own profile and session. Folder import remains available as a fallback.

## Import Proton servers in bulk

1. Download the WireGuard configuration files you want from Proton and put them in one folder. Keep the files private because they contain WireGuard keys. Check your Proton plan's connection limit. [Proton WireGuard configurations](https://protonvpn.com/support/wireguard-configurations)
2. Open **Settings → Network → Proton VPN**, click **Import folder** and select that folder once.
3. Jo3ba validates and imports every `.conf` file in the folder, skips duplicates, assigns distinct loopback ports, and generates the WireProxy configurations. If WireProxy is missing, the app downloads the current release and verifies its SHA-256 digest before installing it locally.

The copied WireGuard files and generated proxy files stay in Jo3ba's local data folder. Settings store only route names, file identifiers, and loopback ports—not WireGuard keys. Imported servers start on demand and stop when the app shuts down. Use **Remove** beside an imported server to delete its route and private files.

Existing external loopback gateways can still be entered under **Settings → Network → Advanced: manual external gateways**, one per line as `Name=socks5h://127.0.0.1:port`.

Each route uses its own local port. When Jo3ba starts, it stops connections that an earlier Jo3ba left running, for example after a crash, because they would keep those ports and their old servers. If another program uses a route's port, the route moves to a free one.

Jo3ba checks only the routes it runs itself (imported WireGuard servers and Proton pool connections). Before a download, it checks that the route reaches YouTube. A download that makes no progress for a minute checks the route again, and after 3 minutes without progress it moves to another route. Manual gateways are not checked before a download, because Jo3ba does not control them. Their failures still show in yt-dlp's errors, and the 3-minute no-progress limit still applies.

## Choose how jobs use the pool

The **VPN route** selector is available in the top-bar Add Download dialog, Add URL, Add Multiple, and Add Subscription.

- **App default** uses the automatic pool when gateways are configured. A job starts on a gateway selected from the pool and can try up to three gateways. It moves to another gateway when the tunnel cannot start or connect, or when YouTube reports an access/IP block, bot check, or rate limit. Other errors do not trigger server cycling. With no configured gateways, App default uses the normal connection.
- **Direct** bypasses the VPN pool.
- A **named server** pins the job to that route. It does not cycle to another server.

Queue items show their active server or Direct status. The job's terminal records the server and loopback endpoint used for each attempt and every server switch. Partial downloads can continue after a switch.

For subscriptions, a named route is used for subscription checks and jobs queued by that subscription. Jobs queued with **App default** join the automatic pool when they run. While a check reads a list, Jo3ba changes the server underneath yt-dlp when a connection fails or stays silent for 15 seconds: yt-dlp asks for the same page again and the list continues there. The check's terminal shows each change. This holds for connections Jo3ba runs itself, not for manual gateways. When YouTube blocks a server, the check starts again on another one, up to three times. To change an existing channel's or playlist's route, use **VPN route…** in its menu in Subscriptions.

A routed download never goes through a proxy as well: the route replaces the proxy of **Settings → Network**, and the proxy list is used only by downloads without a route (Direct, or App default when no route is set up). The route's short timeout and retries replace the ones in **Advanced: timeouts, retries and IP**, and that section's source address and IP version are left out, because they could not reach the route's gateway on this computer.

A clip or time range on a route downloads the whole video through the route, and cuts the part out of it on this computer, because FFmpeg would fetch only the part outside the route. This needs FFmpeg and room for the whole video, which is deleted afterwards. Removing SponsorBlock parts and removing or splitting chapters are left out for such a clip.

The **Audio tracks** setting has no effect on a routed download. A proxy in Streamlink's own config file is not known to Jo3ba and could take a recording off the route.

Routed downloads use yt-dlp's native HTTP and DASH support. Live streams and media that require a separate network downloader are outside this mode. [WireProxy documentation](https://github.com/windtf/wireproxy)
