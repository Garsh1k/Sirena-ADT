using Robust.Shared.Configuration;

namespace Content.Shared.Sirena.CCVar;

[CVarDefs]
public sealed class SirenaCVars
{
    public static readonly CVarDef<bool> ReservePowerEnabled =
        CVarDef.Create("sirena.reserve_power_enabled", true, CVar.SERVERONLY);

    public static readonly CVarDef<int> ReservePowerMinCrew =
        CVarDef.Create("sirena.reserve_power_min_crew", 1, CVar.SERVERONLY);

    public static readonly CVarDef<int> ReservePowerMaxCrew =
        CVarDef.Create("sirena.reserve_power_max_crew", 2, CVar.SERVERONLY);

    public static readonly CVarDef<int> ReservePowerStopCrew =
        CVarDef.Create("sirena.reserve_power_stop_crew", 5, CVar.SERVERONLY);
}
