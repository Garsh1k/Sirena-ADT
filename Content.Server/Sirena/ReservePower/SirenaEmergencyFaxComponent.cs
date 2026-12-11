namespace Content.Server.Sirena.ReservePower;

[RegisterComponent, Access(typeof(SirenaReservePowerSystem))]
public sealed partial class SirenaEmergencyFaxComponent : Component
{
    [DataField]
    public bool NeededPower = true;
}
