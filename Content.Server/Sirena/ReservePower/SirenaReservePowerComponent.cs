using Robust.Shared.Network;

namespace Content.Server.Sirena.ReservePower;

[RegisterComponent, Access(typeof(SirenaReservePowerSystem))]
public sealed partial class SirenaReservePowerComponent : Component
{
    [ViewVariables]
    public HashSet<NetUserId> Crew = new();

    [DataField]
    public SirenaReservePowerStage Stage;

    [DataField]
    public EntityUid? Fax;

    [DataField]
    public string Code = string.Empty;

    [DataField]
    public List<EntityUid> Fed = new();
}

public enum SirenaReservePowerStage : byte
{
    Waiting,
    Offered,
    Granted,
    Closed,
}
