# SourcePluginStats

Command-line tool (.NET 10, C#) for tracking **SourceMod** (Source 1) and **AMX Mod X** (GoldSrc) plugin usage across public game servers, powered directly by [`blaster.net`](https://github.com/alliedmodders/blaster.net).

`SourcePluginStats` queries Valve's Master Server (`IGameServersService/GetServerList` or Steam3 GMS) and `A2S_RULES` in-process via `Blaster.CLI`, tracks historical server sightings in SQLite, resolves server geolocations, and reports newly discovered servers, version distributions, and public ConVar values.

While the official AlliedModders statistics ([`sourcemod.net/stats`](https://www.sourcemod.net/stats), powered by `Blaster.AmStats`) provide global server/player totals and value distributions for registered addon ConVars, `SourcePluginStats` complements them as a local diagnostics tool: you can inspect a version ConVar alongside multiple public feature ConVars simultaneously without central registration, view individual server endpoints with GeoIP locations and version/ConVar change history, and keep known servers hitting temporary UDP timeouts separate in SQLite.

## Key Features

- **In-Process `blaster.net` Integration:** References `Blaster.CLI.csproj` directly—no external child process or multi-hundred-megabyte intermediate `.srv` files required (optional raw archiving via `-saveraw`).
- **Full `Blaster.CLI` Flag Compatibility:** Accepts the same query arguments and `BLASTER_*` environment variables as `Blaster.CLI` (`--appids`, `--transport`, `--steam-webapi-key`, `--concurrency`, `--include-fakeip`, `--max-servers-per-host`, `--no-info`, `--format`, `--log-level`).
- **Reliable Detection & Multi-ConVar Inspection (`-pluginvariable`):** Accepts one or more public plugin ConVars (`FCVAR_NOTIFY`, repeatable or comma-separated). The first ConVar acts as the primary detection key in `A2S_RULES` (e.g. `sm_votekick_use_banfile`), while `-pluginversion` and any additional ConVars are recorded with per-variable value distributions and change tracking on matched servers.
- **Timeout-Resilient SQLite History:** Stores `first_seen_utc` and `last_seen_utc` per plugin in `source_plugin_stats.db`. Known servers experiencing temporary `A2S_RULES` or `A2S_INFO` timeouts are reported separately and aren't misclassified as "new" when they respond again later.
- **Cached GeoIP Lookups:** Resolves locations only for matched plugin servers (cached for 30 days in SQLite), supporting local MaxMind `GeoLite2-City.mmdb` / `GeoLite2-Country.mmdb` databases with an automatic keyless HTTPS fallback (`ipwho.is`).
- **Multi-Format Output & Offline Import:** Prints console tables to `stdout`, exports optional Markdown (`-markdown`) and JSON (`-json`) reports, and imports existing `blaster.net` dumps (`list`, `map`, or `lines`) via `-fromfile`.

---

## Supported Games (Common `--appids`)

Source 1 and GoldSrc titles answering `A2S_RULES` queries can be scanned using their client AppID:

| Game | `--appids` | Notes |
| :--- | :--- | :--- |
| **Left 4 Dead / Left 4 Dead 2** | `500 550` | Default when `--appids` is omitted |
| **Team Fortress 2** | `440` | Pass `--include-fakeip` to cover Valve SDR servers |
| **Counter-Strike: Source** | `240` | Standard `A2S_RULES` support |
| **CS:GO (Standalone)** | `4465480` | Requires SourceMod's `cstrike` extension rules fix (`host_rules_show 1`) |
| **Day of Defeat: Source** | `300` | Standard `A2S_RULES` support |
| **Half-Life 2: Deathmatch** | `320` | Standard `A2S_RULES` support |
| **No More Room in Hell** | `224260` | Standard `A2S_RULES` support |
| **Insurgency (2014) / Day of Infamy** | `222880` / `447820` | Standard `A2S_RULES` support |
| **Black Mesa / Fistful of Frags** | `362890` / `265630` | Standard `A2S_RULES` support |
| **Counter-Strike 1.6 / Condition Zero** | `10` / `80` | GoldSrc / AMX Mod X public CVars |

*(Note: Counter-Strike 2 on Source 2 does not use SourceMod and generally does not answer `A2S_RULES`.)*

---

## Building

Clone `SourcePluginStats` next to [`blaster.net`](https://github.com/Hubfront/blaster.net) (for L4D/large-ruleset A2S fixes, ensure your `blaster.net` checkout includes the multi-packet/challenge fixes):

```text
workspace/
├── blaster.net/
│   └── src/
│       └── Blaster.CLI/
│           └── Blaster.CLI.csproj
└── SourcePluginStats/
    ├── SourcePluginStats.sln
    └── SourcePluginStats/
        └── SourcePluginStats.csproj
```

Publish for Linux (`linux-x64`, either framework-dependent or self-contained):

```bash
cd SourcePluginStats

# Framework-dependent (requires .NET 10 runtime on target host):
dotnet publish SourcePluginStats/SourcePluginStats.csproj -c Release -r linux-x64 --no-self-contained -o ./publish

# Or self-contained (bundles .NET 10 runtime):
dotnet publish SourcePluginStats/SourcePluginStats.csproj -c Release -r linux-x64 --self-contained -o ./publish
```

If `blaster.net` resides in a custom directory, pass `-p:BlasterCliProject=/path/to/blaster.net/src/Blaster.CLI/Blaster.CLI.csproj`.

---

## Usage Examples

### 1. Live Scan with Multi-ConVar Inspection (Left 4 Dead 1 & 2)

Pass multiple public ConVars (`FCVAR_NOTIFY`) by repeating `-pluginvariable` and/or separating names with commas. In this example for [`[L4D1 & L4D2] Votekick (Co-op & Versus)`](https://github.com/Hubfront/L4D1-L4D2-Votekick-Coop-Versus), placing `sm_votekick_use_banfile` (introduced in v4.0, the initial fork from Dragokas's v3.5) **first** specifically matches v4.0+ fork installations while excluding older v3.5 servers. Additional ConVars—covering both inherited permissions (`sm_votekick_accessflag`, `sm_votekick_vetoflag`) and options added in v5.0/v6.0 (`sm_votekick_initiator_anonymous`, `sm_votekick_otherteam_info_level`, `sm_votekick_show_admin_kick_reason`)—are inspected across matched servers (reporting `<not in A2S_RULES>` on versions predating a ConVar and `<empty>` when left blank):

```bash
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
```

*(For automated `cron` or `systemd` runs without passing `--steam-webapi-key` on the command line, see Example 4 below.)*

### 2. Team Fortress 2 (including Valve SDR / FakeIP servers)

```bash
./publish/SourcePluginStats \
  --appids 440 \
  --include-fakeip \
  --steam-webapi-key YOUR_STEAM_WEBAPI_KEY \
  -plugin "My TF2 Plugin" \
  -pluginvariable "sm_myplugin_enable" \
  -pluginversion "sm_myplugin_version"
```

### 3. Import Existing `blaster.net` Dump Files

```bash
./publish/SourcePluginStats \
  -fromfile ~/l4d-12-2026.srv \
  -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" \
  -pluginvariable "sm_votekick_use_banfile" \
  -pluginvariable "sm_votekick_accessflag,sm_votekick_initiator_anonymous" \
  -pluginvariable "sm_votekick_otherteam_info_level,sm_votekick_show_admin_kick_reason,sm_votekick_vetoflag" \
  -pluginversion "l4d_votekick_version"
```

### 4. Linux Wrapper Script & Automated Daily `cron` Job

To keep your Steam Web API key out of both the process list (`ps aux`) and your shell history, store it in a `0600` environment file and create a lightweight wrapper in `~/.local/bin`:

```bash
mkdir -p ~/.config/sourcepluginstats ~/.local/bin ~/stats
chmod 700 ~/.config/sourcepluginstats

# 1. Store Steam Web API key with owner-only permissions (0600)
(umask 077 && cat << 'EOF' > ~/.config/sourcepluginstats/env
export STEAM_WEBAPI_KEY="YOUR_STEAM_WEBAPI_KEY"
EOF
)

# 2. Create wrapper script preserving working directory, signals, and exit codes
cat << 'EOF' > ~/.local/bin/sourcepluginstats
#!/usr/bin/env bash
set -euo pipefail

ENV_FILE="$HOME/.config/sourcepluginstats/env"
if [[ -r "$ENV_FILE" ]]; then
    . "$ENV_FILE"
fi

exec "$HOME/SourcePluginStats/publish/SourcePluginStats" "$@"
EOF
chmod +x ~/.local/bin/sourcepluginstats
```

You can now run `sourcepluginstats` interactively from any directory without passing `--steam-webapi-key`, and schedule a daily run via `crontab -e` (using the explicit `$HOME/.local/bin` path for `cron`):

```cron
10 16 * * * $HOME/.local/bin/sourcepluginstats --appids 500 550 --transport web-api -db $HOME/stats/source_plugin_stats.db -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" -pluginvariable "sm_votekick_use_banfile,sm_votekick_accessflag,sm_votekick_initiator_anonymous,sm_votekick_otherteam_info_level,sm_votekick_show_admin_kick_reason,sm_votekick_vetoflag" -pluginversion "l4d_votekick_version" -markdown $HOME/stats/votekick-latest.md > $HOME/stats/votekick-latest.txt 2>> $HOME/stats/cron.log
```

---

## CLI Reference

### Plugin Tracking Options

| Option | Description |
| :--- | :--- |
| `-plugin <NAME>` | Display name and SQLite tracking key for the plugin *(required)*. |
| `-pluginvariable <CVAR[,CVAR2,...]>` | Public ConVar(s) (`FCVAR_NOTIFY`) exposed in `A2S_RULES` *(repeatable or comma-separated)*. The **first** ConVar acts as the primary plugin detection key; any additional ConVars are inspected on matched servers (reporting `<not in A2S_RULES>` if absent on older plugin versions, and `<empty>` if set to an empty string). Markdown reports (`-markdown`) render a dedicated column per ConVar, while console tables summarize multiple ConVars inline. |
| `-pluginversion <CVAR>` | Optional public version ConVar (`FCVAR_NOTIFY`) in `A2S_RULES` (e.g. `l4d_votekick_version`). Used as a fallback detection key only when `-pluginvariable` is omitted. |

*(Note: Source and GoldSrc engines only include ConVars flagged with `FCVAR_NOTIFY` in `A2S_RULES` responses.)*

### `Blaster.CLI` Compatible Query Options

| Option | Description |
| :--- | :--- |
| `--appids <IDS>` | Space- or comma-separated Valve client AppIDs to query (default: `500 550`). When passed explicitly with `-fromfile`, filters multi-game dumps down to those AppIDs. |
| `--transport <web-api\|steam>` | Master Server transport (default: `web-api`, or `steam` when Steam credentials are provided without a Web API key). |
| `--steam-webapi-key <KEY>` | Steam Web API key for `web-api` transport (alias: `-apikey`; or env `BLASTER_STEAM_WEBAPI_KEY` / `STEAM_WEBAPI_KEY`). |
| `--steam-username <USER>` | Steam username for `steam` transport (or env `BLASTER_STEAM_USERNAME`). |
| `--steam-password <PASS>` | Steam password for `steam` transport (or env `BLASTER_STEAM_PASSWORD`). |
| `--concurrency <N>` | Maximum concurrent game servers to query (default: `10`). |
| `--include-fakeip` | Include Valve SDR / FakeIP servers via `QueryByFakeIP` (recommended for TF2 / AppID `440`). |
| `--max-servers-per-host <N>` | Drop spam/redirect farm IPs hosting more than `N` servers (default: `100`; `0` disables; or env `BLASTER_MAX_SERVERS_PER_HOST`). |
| `--no-info` | Skip `A2S_INFO` queries for faster scans while preserving known server names and OS metadata from SQLite history. |
| `--format <list\|map\|lines>` | Output format when saving raw dumps via `-saveraw` (default: `list`). |
| `--log-level <LEVEL>` | Diagnostic logger verbosity on `stderr`: `trace`, `debug`, `info`, `warn`, `error`, `critical`, `none` (default: `warn`). |

### Storage, GeoIP & Output Options

| Option | Description |
| :--- | :--- |
| `-fromfile <PATH>` | Import existing `blaster.net` dump file(s) (`list`, `map`, or `lines` auto-detected; alias: `-input`; repeatable). |
| `-saveraw <PATH>` | Also write raw `blaster.net` query output to `<PATH>` using `--format`. |
| `-blaster <PATH>` | Invoke an external `Blaster.CLI` binary instead of in-process querying (passes credentials via `BLASTER_*` environment variables). |
| `-db <PATH>` | SQLite history database path (default: `./source_plugin_stats.db`; alias: `-database`). |
| `-geoip <PATH.mmdb>` | Path to a local MaxMind / DB-IP `GeoLite2-City.mmdb` or `GeoLite2-Country.mmdb` file (alias: `-geoipdb`). |
| `--no-geoip-api` | Disable the keyless HTTPS GeoIP fallback (`ipwho.is`) when no local `.mmdb` database is found. |
| `-markdown <PATH.md>` | Write a formatted GitHub-Flavored Markdown report to `<PATH.md>` (alias: `-report`). |
| `-json <PATH.json>` | Write a structured JSON report to `<PATH.json>`. |
| `--help`, `-h` | Show usage examples and CLI option reference. |

---

## GeoIP Setup

`SourcePluginStats` resolves geolocations only for servers that match your plugin (skipping thousands of unrelated servers) using a three-tier lookup order:

1. **SQLite Cache (`geoip_cache`):** Resolved public IP locations are cached for **30 days** in SQLite. Loopback, RFC1918 private addresses, and Valve SDR FakeIPs (`169.254.0.0/16`) are classified locally as `SDR` without external queries.
2. **Local `.mmdb` Database (Optional, Recommended for Large Scans):** Pass `-geoip /path/to/GeoLite2-City.mmdb` (or `GeoLite2-Country.mmdb`), or place the file in the current working directory, the application directory, `/usr/share/GeoIP/`, or `/var/lib/GeoIP/` for automatic detection.
3. **Keyless HTTPS Fallback (`ipwho.is`):** Used automatically on cache misses when no `.mmdb` file is installed (paced at 150 ms and capped at 150 uncached lookups per run; pass `--no-geoip-api` for strictly offline runs).

---

## Responsible Querying

Each live scan sends UDP `A2S_INFO` and `A2S_RULES` queries to the game servers returned for the selected AppIDs. Please keep automated `cron` or `systemd` schedules conservative (e.g., **once daily or weekly**) and stick to the gentle default concurrency (`--concurrency 10`, recommended guideline `10–20`).

If you track multiple plugins across the same AppIDs, capture a single snapshot with `-saveraw scan.json` and evaluate additional plugins offline via `-fromfile scan.json` so game servers are queried only once.

---

## License

Licensed under the **GNU General Public License v3.0 or later** (`GPL-3.0-or-later`), matching `blaster.net`. See [`LICENSE`](LICENSE) for the full text.

