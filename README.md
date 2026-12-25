# SourcePluginStats

Command-line tool (.NET 10, C#) for tracking **SourceMod** (Source 1) and **AMX Mod X** (GoldSrc) plugin usage across public game servers, powered directly by [`blaster.net`](https://github.com/alliedmodders/blaster.net).

`SourcePluginStats` queries Valve's Master Server (`IGameServersService/GetServerList` or Steam3 GMS) and `A2S_RULES` in-process via `Blaster.CLI`, tracks historical server sightings in SQLite, resolves server geolocations, and reports newly discovered servers, version distributions, and public ConVar values.

## Key Features

- **In-Process `blaster.net` Integration:** References `Blaster.CLI.csproj` directly—no external child process or multi-hundred-megabyte intermediate `.srv` files required (optional raw archiving via `-saveraw`).
- **Full `Blaster.CLI` Flag Compatibility:** Accepts the same query arguments and `BLASTER_*` environment variables as `Blaster.CLI` (`--appids`, `--transport`, `--steam-webapi-key`, `--concurrency`, `--include-fakeip`, `--max-servers-per-host`, `--no-info`, `--format`, `--log-level`).
- **Reliable Detection via Unique ConVars (`-pluginvariable`):** Matches servers primarily by a unique public plugin ConVar (`FCVAR_NOTIFY`) in `A2S_RULES` (e.g. `sm_votekick_use_banfile`), while treating `-pluginversion` as optional metadata (or as fallback detection when no `-pluginvariable` is given).
- **Timeout-Resilient SQLite History:** Stores `first_seen_utc` and `last_seen_utc` per plugin in `source_plugin_stats.db`. Known servers experiencing temporary `A2S_RULES` or `A2S_INFO` timeouts are reported separately and aren't misclassified as "new" when they respond again later.
- **Cached GeoIP Lookups:** Resolves locations only for matched plugin servers (cached for 30 days in SQLite), supporting local MaxMind `GeoLite2-City.mmdb` / `GeoLite2-Country.mmdb` databases with an automatic keyless HTTPS fallback (`ipwho.is`).
- **Multi-Format Output & Offline Import:** Prints console tables to `stdout`, exports optional Markdown (`-markdown`) and JSON (`-json`) reports, and imports existing `blaster.net` dumps (`list`, `map`, or `lines`) via `-fromfile`.

---

## Supported Games (Common `--appids`)

Any Source 1 or GoldSrc title answering `A2S_RULES` queries can be scanned using its client AppID:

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

### 1. Live Scan (Left 4 Dead 1 & 2)

```bash
./publish/SourcePluginStats \
  --appids 500 550 \
  --transport web-api \
  --steam-webapi-key YOUR_STEAM_WEBAPI_KEY \
  -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" \
  -pluginvariable "sm_votekick_use_banfile" \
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
  -pluginversion "sm_myplugin_version"
```

### 3. Import Existing `blaster.net` Dump Files

```bash
./publish/SourcePluginStats \
  -fromfile ~/l4d-12-2026.srv \
  -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" \
  -pluginvariable "sm_votekick_use_banfile" \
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
10 16 * * * $HOME/.local/bin/sourcepluginstats --appids 500 550 --transport web-api -db $HOME/stats/source_plugin_stats.db -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" -pluginvariable "sm_votekick_use_banfile" -pluginversion "l4d_votekick_version" -markdown $HOME/stats/votekick-latest.md > $HOME/stats/votekick-latest.txt 2>> $HOME/stats/cron.log
```

---

## Responsible Querying

Each live scan sends UDP `A2S_INFO` and `A2S_RULES` queries to the game servers returned for the selected AppIDs. Please keep automated `cron` or `systemd` schedules conservative (e.g., **once daily or weekly**) and stick to the gentle default concurrency (`--concurrency 10`, recommended guideline `10–20`).

If you track multiple plugins across the same AppIDs, capture a single snapshot with `-saveraw scan.json` and evaluate additional plugins offline via `-fromfile scan.json` so game servers are queried only once.

---

## License

Licensed under the **GNU General Public License v3.0 or later** (`GPL-3.0-or-later`), matching `blaster.net`. See [`LICENSE`](LICENSE) for the full text.
