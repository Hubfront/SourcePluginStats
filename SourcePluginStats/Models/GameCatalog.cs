// SPDX-License-Identifier: GPL-3.0-or-later

namespace SourcePluginStats.Models;

/// <summary>
/// Maps common SourceMod (Source 1) and AMX Mod X (GoldSrc) Valve AppIDs to readable game names
/// when A2S_INFO is skipped (--no-info) or omitted.
/// </summary>
public static class GameCatalog
{
    private static readonly Dictionary<int, string> KnownGames = new()
    {
        // GoldSrc (AMX Mod X)
        [10] = "Counter-Strike 1.6",
        [20] = "Team Fortress Classic",
        [30] = "Day of Defeat",
        [40] = "Deathmatch Classic",
        [50] = "Half-Life: Opposing Force",
        [70] = "Half-Life",
        [80] = "Counter-Strike: Condition Zero",

        // Source 1 (SourceMod)
        [240] = "Counter-Strike: Source",
        [300] = "Day of Defeat: Source",
        [320] = "Half-Life 2: Deathmatch",
        [440] = "Team Fortress 2",
        [500] = "Left 4 Dead",
        [550] = "Left 4 Dead 2",
        [630] = "Alien Swarm",
        [730] = "CS2 / CS:GO Legacy",
        [4000] = "Garry's Mod",
        [17500] = "Zombie Panic! Source",
        [17550] = "Age of Chivalry",
        [17570] = "Pirates, Vikings, and Knights II",
        [17710] = "Nuclear Dawn",
        [222880] = "Insurgency",
        [224260] = "No More Room in Hell",
        [238430] = "Contagion",
        [265630] = "Fistful of Frags",
        [317360] = "Double Action: Boogaloo",
        [362890] = "Black Mesa",
        [447820] = "Day of Infamy",
        [563560] = "Alien Swarm: Reactive Drop",
        [1012110] = "Military Conflict: Vietnam",
        [4465480] = "Counter-Strike: Global Offensive"
    };

    public static string ResolveGameTitle(int appId, string? reportedGameName = null)
    {
        if (KnownGames.TryGetValue(appId, out string? knownTitle))
            return knownTitle;

        if (!string.IsNullOrWhiteSpace(reportedGameName))
            return reportedGameName.Trim();

        return appId > 0 ? $"AppID {appId}" : "Unknown";
    }
}
