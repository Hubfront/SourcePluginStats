[SIZE="5"][B][COLOR="Navy"]SourcePluginStats[/COLOR][/B][/SIZE]
[I]Command-line tool (.NET 10, C#) for tracking SourceMod (Source 1) and AMX Mod X (GoldSrc) plugin usage across public game servers[/I]

[B]Author:[/B] Hubfront
[B]License:[/B] [URL="https://github.com/Hubfront/SourcePluginStats/blob/main/LICENSE"]GPL-3.0-or-later[/URL]
[B]GitHub Repository:[/B] [URL="https://github.com/Hubfront/SourcePluginStats"]Hubfront/SourcePluginStats[/URL]
[B]Latest Release:[/B] [URL="https://github.com/Hubfront/SourcePluginStats/releases/latest"]GitHub Releases (Latest)[/URL]
[B]Powered by:[/B] [URL="https://github.com/alliedmodders/blaster.net"]alliedmodders/blaster.net[/URL] (build against [URL="https://github.com/Hubfront/blaster.net"]Hubfront/blaster.net[/URL] for large-ruleset / L4D multi-packet fixes)


[SIZE="3"][B][COLOR="Navy"]Description[/COLOR][/B][/SIZE]
[B]SourcePluginStats[/B] is a diagnostics companion for SourceMod and AMX Mod X plugin maintainers who want deeper insight into how their plugins are deployed and configured on public game servers.

Powered in-process by AlliedModders' [URL="https://github.com/alliedmodders/blaster.net"]blaster.net[/URL], it queries Valve's Master Server ([FONT="Courier New"]IGameServersService/GetServerList[/FONT] or Steam3 GMS) and [FONT="Courier New"]A2S_RULES[/FONT], stores historical sightings in SQLite, resolves server geolocations, and generates console, Markdown, and JSON reports covering active servers, newly discovered servers, version adoption, and real-world public ConVar values.

While the official AlliedModders statistics ([URL="https://www.sourcemod.net/stats"]sourcemod.net/stats[/URL], powered by [FONT="Courier New"]Blaster.AmStats[/FONT]) already provide global server/player totals and value distributions for registered addon ConVars, [B]SourcePluginStats[/B] complements them for local maintainer diagnostics: you can inspect a version ConVar alongside multiple public feature ConVars simultaneously without central registration (useful for forks or newly introduced ConVars), view individual server endpoints with GeoIP locations and version/ConVar change history, and keep known servers that hit temporary UDP timeouts separate in SQLite rather than losing them from a single-pass snapshot.


[SIZE="3"][B][COLOR="Navy"]Key Features[/COLOR][/B][/SIZE]
[LIST]
[*][B]In-Process blaster.net Integration:[/B] References [FONT="Courier New"]Blaster.CLI[/FONT] directly in memory without spawning external processes or writing multi-hundred-megabyte intermediate [FONT="Courier New"].srv[/FONT] dump files (optional raw capture via [FONT="Courier New"]-saveraw[/FONT]).
[*][B]Reliable Detection & Multi-ConVar Inspection ([FONT="Courier New"]-pluginvariable[/FONT]):[/B] Accepts one or more public plugin ConVars ([FONT="Courier New"]FCVAR_NOTIFY[/FONT], repeatable or comma-separated). The first ConVar acts as the primary detection key in [FONT="Courier New"]A2S_RULES[/FONT], while [FONT="Courier New"]-pluginversion[/FONT] and any additional ConVars are recorded with per-variable value distributions and change tracking on matched servers.
[*][B]Full Blaster.CLI Flag Compatibility:[/B] Accepts standard [FONT="Courier New"]Blaster.CLI[/FONT] options and [FONT="Courier New"]BLASTER_*[/FONT] / [FONT="Courier New"]STEAM_WEBAPI_KEY[/FONT] environment variables ([FONT="Courier New"]--appids[/FONT], [FONT="Courier New"]--transport[/FONT], [FONT="Courier New"]--steam-webapi-key[/FONT], [FONT="Courier New"]--concurrency[/FONT], [FONT="Courier New"]--include-fakeip[/FONT], [FONT="Courier New"]--max-servers-per-host[/FONT], [FONT="Courier New"]--no-info[/FONT], [FONT="Courier New"]--format[/FONT], [FONT="Courier New"]--log-level[/FONT]).
[*][B]Timeout-Resilient SQLite History & Change Tracking:[/B] Tracks [FONT="Courier New"]first_seen_utc[/FONT] and [FONT="Courier New"]last_seen_utc[/FONT] per plugin in SQLite. Known servers experiencing temporary [FONT="Courier New"]A2S_RULES[/FONT] or [FONT="Courier New"]A2S_INFO[/FONT] timeouts are listed separately so they are not misclassified as newly discovered servers on subsequent runs, while version upgrades and ConVar value changes on known servers are highlighted explicitly.
[*][B]Cached GeoIP Resolution:[/B] Resolves locations only for matched plugin servers (cached for 30 days in SQLite) using local MaxMind [FONT="Courier New"]GeoLite2-City.mmdb[/FONT] / [FONT="Courier New"]GeoLite2-Country.mmdb[/FONT] databases or an automatic keyless HTTPS fallback ([FONT="Courier New"]ipwho.is[/FONT]).
[*][B]Multi-Format Reports & Offline Import:[/B] Outputs summary tables to [FONT="Courier New"]stdout[/FONT], exports optional Markdown ([FONT="Courier New"]-markdown[/FONT]) and JSON ([FONT="Courier New"]-json[/FONT]) reports, and imports existing [FONT="Courier New"]blaster.net[/FONT] dumps ([FONT="Courier New"]list[/FONT], [FONT="Courier New"]map[/FONT], or [FONT="Courier New"]lines[/FONT]) via [FONT="Courier New"]-fromfile[/FONT].
[/LIST]


[SIZE="3"][B][COLOR="Navy"]Supported Games (Common --appids)[/COLOR][/B][/SIZE]
Most Source 1 and GoldSrc games answering [FONT="Courier New"]A2S_RULES[/FONT] queries can be scanned via their client AppID:
[LIST]
[*][B]Left 4 Dead / Left 4 Dead 2:[/B] [FONT="Courier New"]500 550[/FONT] (default when [FONT="Courier New"]--appids[/FONT] is omitted)
[*][B]Team Fortress 2:[/B] [FONT="Courier New"]440[/FONT] (pass [FONT="Courier New"]--include-fakeip[/FONT] to include Valve SDR servers)
[*][B]Counter-Strike: Source:[/B] [FONT="Courier New"]240[/FONT]
[*][B]CS:GO (Standalone):[/B] [FONT="Courier New"]4465480[/FONT] (requires SourceMod's [FONT="Courier New"]cstrike[/FONT] rules fix / [FONT="Courier New"]host_rules_show 1[/FONT])
[*][B]Day of Defeat: Source / HL2: Deathmatch:[/B] [FONT="Courier New"]300[/FONT] / [FONT="Courier New"]320[/FONT]
[*][B]No More Room in Hell / Insurgency / Day of Infamy:[/B] [FONT="Courier New"]224260[/FONT] / [FONT="Courier New"]222880[/FONT] / [FONT="Courier New"]447820[/FONT]
[*][B]Black Mesa / Fistful of Frags:[/B] [FONT="Courier New"]362890[/FONT] / [FONT="Courier New"]265630[/FONT]
[*][B]Counter-Strike 1.6 / Condition Zero (GoldSrc / AMX Mod X):[/B] [FONT="Courier New"]10[/FONT] / [FONT="Courier New"]80[/FONT]
[/LIST]
[I](Note: Counter-Strike 2 on Source 2 does not run SourceMod and generally does not answer [FONT="Courier New"]A2S_RULES[/FONT] queries.)[/I]


[SIZE="3"][B][COLOR="Navy"]Requirements & Building[/COLOR][/B][/SIZE]
Requires the [B].NET 10 SDK[/B] and a sibling checkout of [FONT="Courier New"]blaster.net[/FONT]. Until the multi-packet and challenge fixes for large [FONT="Courier New"]A2S_RULES[/FONT] payloads (such as Left 4 Dead 1 & 2) are merged upstream, clone [URL="https://github.com/Hubfront/blaster.net"]Hubfront/blaster.net[/URL] next to [URL="https://github.com/Hubfront/SourcePluginStats"]Hubfront/SourcePluginStats[/URL]:

[CODE]
git clone https://github.com/Hubfront/blaster.net.git
git clone https://github.com/Hubfront/SourcePluginStats.git
cd SourcePluginStats

# Framework-dependent build (requires .NET 10 runtime on target host):
dotnet publish SourcePluginStats/SourcePluginStats.csproj -c Release -r linux-x64 --no-self-contained -o ./publish

# Or self-contained build (bundles .NET 10 runtime):
dotnet publish SourcePluginStats/SourcePluginStats.csproj -c Release -r linux-x64 --self-contained -o ./publish
[/CODE]


[SIZE="3"][B][COLOR="Navy"]Usage Examples[/COLOR][/B][/SIZE]
[B]1. Live Scan with Multi-ConVar Inspection (Left 4 Dead 1 & 2):[/B]
Placing a long-standing ConVar ([FONT="Courier New"]sm_votekick_use_banfile[/FONT]) first ensures servers running older pre-v4.0 releases are still matched, while newer ConVars introduced after v4.0 are inspected across active installations (reporting [FONT="Courier New"]<not in A2S_RULES>[/FONT] on legacy versions and [FONT="Courier New"]<empty>[/FONT] when left blank):
[CODE]
./publish/SourcePluginStats \
  --appids 500 550 \
  --transport web-api \
  --steam-webapi-key YOUR_STEAM_WEBAPI_KEY \
  -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" \
  -pluginvariable "sm_votekick_use_banfile" \
  -pluginvariable "sm_votekick_accessflag,sm_votekick_initiator_anonymous" \
  -pluginvariable "sm_votekick_otherteam_info_level,sm_votekick_show_admin_kick_reason,sm_votekick_vetoflag" \
  -pluginversion "l4d_votekick_version" \
  -markdown ~/stats/votekick-latest.md
[/CODE]

[B]2. Team Fortress 2 (including Valve SDR / FakeIP servers):[/B]
[CODE]
./publish/SourcePluginStats \
  --appids 440 \
  --include-fakeip \
  --steam-webapi-key YOUR_STEAM_WEBAPI_KEY \
  -plugin "My TF2 Plugin" \
  -pluginvariable "sm_myplugin_enable" \
  -pluginversion "sm_myplugin_version"
[/CODE]

[B]3. Offline Evaluation from an Existing blaster.net Dump:[/B]
[CODE]
./publish/SourcePluginStats \
  -fromfile ~/l4d-scan.srv \
  -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" \
  -pluginvariable "sm_votekick_use_banfile" \
  -pluginvariable "sm_votekick_accessflag,sm_votekick_initiator_anonymous" \
  -pluginvariable "sm_votekick_otherteam_info_level,sm_votekick_show_admin_kick_reason,sm_votekick_vetoflag" \
  -pluginversion "l4d_votekick_version"
[/CODE]

For the full CLI reference, GeoIP setup, and a Linux wrapper script + daily [FONT="Courier New"]cron[/FONT] setup keeping [FONT="Courier New"]STEAM_WEBAPI_KEY[/FONT] out of [FONT="Courier New"]ps aux[/FONT] and shell history, see the [URL="https://github.com/Hubfront/SourcePluginStats#readme"]README on GitHub[/URL].


[SIZE="3"][B][COLOR="Navy"]Responsible Querying[/COLOR][/B][/SIZE]
Live scans send UDP [FONT="Courier New"]A2S_INFO[/FONT] and [FONT="Courier New"]A2S_RULES[/FONT] packets to public game servers returned for the selected AppIDs. Please keep automated [FONT="Courier New"]cron[/FONT] or [FONT="Courier New"]systemd[/FONT] schedules conservative (e.g., [B]once daily or weekly[/B]) and stick to the gentle default concurrency ([FONT="Courier New"]--concurrency 10[/FONT], recommended range [FONT="Courier New"]10-20[/FONT]).

If you maintain multiple plugins for the same game, capture a single raw snapshot via [FONT="Courier New"]-saveraw scan.json[/FONT] and evaluate additional plugins offline via [FONT="Courier New"]-fromfile scan.json[/FONT] so servers are queried only once.


[SIZE="3"][B][COLOR="Navy"]Changelog[/COLOR][/B][/SIZE]
[SPOILER]
[B]v1.0.0 (2026-12-25)[/B]
[LIST]
[*]Initial public release.
[/LIST]
[/SPOILER]

