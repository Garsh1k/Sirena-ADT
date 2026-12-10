using System.Linq;
using Content.Server.Ame.Components;
using Content.Server.Chat.Systems;
using Content.Server.Fax;
using Content.Server.GameTicking;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Power.Generation.Teg;
using Content.Server.Power.SMES;
using Content.Server.Shuttles.Components;
using Content.Server.Singularity.Components;
using Content.Server.Solar.Components;
using Content.Server.Station.Systems;
using Content.Server.Tesla.Components;
using Content.Shared.ADT.Power.Generation.FissionGenerator;
using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Content.Shared.Dataset;
using Content.Shared.DeviceNetwork;
using Content.Shared.DeviceNetwork.Events;
using Content.Shared.Examine;
using Content.Shared.Fax.Components;
using Content.Shared.GameTicking;
using Content.Shared.NodeContainer;
using Content.Shared.Paper;
using Content.Shared.Power;
using Content.Shared.Power.Components;
using Content.Shared.Sirena.CCVar;
using Robust.Shared.Audio;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.Sirena.ReservePower;

public sealed partial class SirenaReservePowerSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private ISharedAdminLogManager _adminLog = default!;
    [Dependency] private BatterySystem _battery = default!;
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private FaxSystem _fax = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private NodeContainerSystem _nodes = default!;
    [Dependency] private PowerReceiverSystem _receiver = default!;
    [Dependency] private StationSystem _station = default!;

    private const string CentcomStampName = "stamp-component-stamped-name-centcom";
    private const string CentcomStampState = "paper_stamp-centcom";
    private static readonly Color CentcomStampColor = Color.FromHex("#006600");
    private static readonly ProtoId<LocalizedDatasetPrototype> Operators = "CentComOperatorNames";
    private static readonly ProtoId<SoundCollectionPrototype> PowerOnSound = "ADTPowerOn";
    private static readonly ProtoId<SoundCollectionPrototype> PowerOffSound = "ADTPowerOff";
    private static readonly string[] BridgeFaxNames = ["мост", "bridge"];

    private static readonly Type[] EngineGenerators =
    [
        typeof(RadiationCollectorComponent),
        typeof(TeslaCoilComponent),
        typeof(GasTurbineComponent),
        typeof(AmeControllerComponent),
        typeof(TegGeneratorComponent),
    ];

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawn);
        SubscribeLocalEvent<RoundStartedEvent>(OnRoundStarted);
        SubscribeLocalEvent<SirenaReservePowerDeskComponent, DeviceNetworkPacketEvent>(OnDeskPacket);
        SubscribeLocalEvent<SirenaEmergencyFaxComponent, PowerChangedEvent>(OnFaxPowerChanged);
        SubscribeLocalEvent<SirenaEmergencyFaxComponent, ExaminedEvent>(OnFaxExamined);
    }

    private void OnPlayerSpawn(PlayerSpawnCompleteEvent ev)
    {
        if (!ev.Silent)
            AddCrew(ev.Station, ev.Player.UserId);
    }

    private void OnRoundStarted(RoundStartedEvent ev)
    {
        var query = EntityQueryEnumerator<SirenaReservePowerComponent>();
        while (query.MoveNext(out var station, out var reserve))
        {
            Evaluate((station, reserve));
        }
    }

    public void AddCrew(EntityUid station, NetUserId user)
    {
        if (!HasComp<StationCentcommComponent>(station))
            return;

        var reserve = EnsureComp<SirenaReservePowerComponent>(station);
        if (reserve.Stage == SirenaReservePowerStage.Closed || !reserve.Crew.Add(user))
            return;

        if (_ticker.RunLevel == GameRunLevel.InRound)
            Evaluate((station, reserve));
    }

    private void Evaluate(Entity<SirenaReservePowerComponent> station)
    {
        var crew = station.Comp.Crew.Count;

        if (crew >= _cfg.GetCVar(SirenaCVars.ReservePowerStopCrew))
        {
            Close(station);
            return;
        }

        if (station.Comp.Stage != SirenaReservePowerStage.Waiting || !_cfg.GetCVar(SirenaCVars.ReservePowerEnabled))
            return;

        if (crew > _cfg.GetCVar(SirenaCVars.ReservePowerMaxCrew))
            station.Comp.Stage = SirenaReservePowerStage.Closed;
        else if (crew >= _cfg.GetCVar(SirenaCVars.ReservePowerMinCrew))
            Offer(station);
    }

    private void Offer(Entity<SirenaReservePowerComponent> station)
    {
        if (FindBridgeFax(station) is not { } fax)
            return;

        station.Comp.Stage = SirenaReservePowerStage.Offered;
        station.Comp.Fax = fax;
        station.Comp.Code = Loc.GetString("sirena-reserve-power-code", ("number", _random.Next(1000, 10000).ToString()));

        if (TryComp<ApcPowerReceiverComponent>(fax, out var receiver))
        {
            EnsureComp<SirenaEmergencyFaxComponent>(fax).NeededPower = receiver.NeedsPower;
            _receiver.SetNeedsPower(fax, false, receiver);
        }

        if (receiver == null || receiver.Powered)
            _fax.Refresh(fax);

        Print(fax, "sirena-reserve-power-offer-name", Loc.GetString("sirena-reserve-power-offer",
            ("station", Name(station)),
            ("code", station.Comp.Code),
            ("stop", _cfg.GetCVar(SirenaCVars.ReservePowerStopCrew)),
            ("operator", PickOperator())));

        _adminLog.Add(LogType.Action, LogImpact.Medium,
            $"Central Command offered reserve power to {ToPrettyString(station):station} via {ToPrettyString(fax):fax}, request {station.Comp.Code}");
    }

    private EntityUid? FindBridgeFax(EntityUid station)
    {
        EntityUid? command = null;

        var query = EntityQueryEnumerator<FaxMachineComponent>();
        while (query.MoveNext(out var uid, out var fax))
        {
            if (_station.GetOwningStation(uid) != station)
                continue;

            var name = fax.FaxName.Trim().ToLowerInvariant();
            if (BridgeFaxNames.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
                return uid;

            if (fax.ReceiveStationGoal)
                command ??= uid;
        }

        return command;
    }

    private void OnFaxPowerChanged(Entity<SirenaEmergencyFaxComponent> ent, ref PowerChangedEvent args)
    {
        if (args.Powered)
            _fax.Refresh(ent);
    }

    private void OnDeskPacket(Entity<SirenaReservePowerDeskComponent> desk, ref DeviceNetworkPacketEvent args)
    {
        if (!args.Data.TryGetValue(DeviceNetworkConstants.Command, out string? command)
            || command != FaxConstants.FaxPrintCommand
            || !args.Data.TryGetValue(FaxConstants.FaxPaperContentData, out string? content))
            return;

        var query = EntityQueryEnumerator<SirenaReservePowerComponent>();
        while (query.MoveNext(out var station, out var reserve))
        {
            if (reserve.Stage != SirenaReservePowerStage.Offered || !content.Contains(reserve.Code))
                continue;

            args.Data.TryGetValue(FaxConstants.FaxPaperStampedByData, out List<StampDisplayInfo>? stamps);
            if (IsSignedOriginal(stamps))
                Grant((station, reserve));
            else if (BridgeFax((station, reserve)) is { } fax)
                Print(fax, "sirena-reserve-power-unsigned-name", Loc.GetString("sirena-reserve-power-unsigned"));

            return;
        }
    }

    private static bool IsSignedOriginal(List<StampDisplayInfo>? stamps)
    {
        return stamps != null
            && stamps.Any(s => s.Type == StampType.Signature)
            && stamps.Any(s => s.Type == StampType.RubberStamp && s.StampedName == CentcomStampName);
    }

    private void Grant(Entity<SirenaReservePowerComponent> station)
    {
        var smes = FindMainSmes(station);
        if (smes.Count == 0)
        {
            if (BridgeFax(station) is { } fax)
                Print(fax, "sirena-reserve-power-no-smes-name", Loc.GetString("sirena-reserve-power-no-smes"));

            return;
        }

        station.Comp.Stage = SirenaReservePowerStage.Granted;

        foreach (var uid in smes)
        {
            if (!TryComp<BatteryComponent>(uid, out var battery) || !TryComp<PowerNetworkBatteryComponent>(uid, out var network))
                continue;

            _battery.SetCharge((uid, battery), battery.MaxCharge);
            AddComp(uid, new BatterySelfRechargerComponent { AutoRechargeRate = network.MaxSupply });
            station.Comp.Fed.Add(uid);
        }

        _chat.DispatchStationAnnouncement(station,
            Loc.GetString("sirena-reserve-power-announcement", ("stop", _cfg.GetCVar(SirenaCVars.ReservePowerStopCrew))),
            Loc.GetString("sirena-reserve-power-sender"),
            announcementSound: new SoundCollectionSpecifier(PowerOnSound));

        RestoreFax(station.Comp.Fax);

        _adminLog.Add(LogType.Action, LogImpact.Medium,
            $"Central Command started reserve power for {ToPrettyString(station):station} on {station.Comp.Fed.Count} SMES, request {station.Comp.Code}");
    }

    private List<EntityUid> FindMainSmes(EntityUid station)
    {
        var engine = new List<EntityUid>();
        var generator = new List<EntityUid>();

        var query = EntityQueryEnumerator<SmesComponent, BatteryChargerComponent, NodeContainerComponent>();
        while (query.MoveNext(out var uid, out _, out var charger, out var container))
        {
            if (_station.GetOwningStation(uid) != station
                || HasComp<BatterySelfRechargerComponent>(uid)
                || !_nodes.TryGetNode<Node>(container, charger.NodeId, out var input)
                || input.NodeGroup is not { } net)
                continue;

            if (net.Nodes.Any(node => IsEngine(node.Owner)))
                engine.Add(uid);
            else if (net.Nodes.Any(node => IsGenerator(node.Owner)))
                generator.Add(uid);
        }

        return engine.Count > 0 ? engine : generator;
    }

    private bool IsEngine(EntityUid uid)
    {
        return EngineGenerators.Any(type => HasComp(uid, type));
    }

    private bool IsGenerator(EntityUid uid)
    {
        return HasComp<PowerSupplierComponent>(uid) && !HasComp<SolarPanelComponent>(uid);
    }

    private void Close(Entity<SirenaReservePowerComponent> station)
    {
        var stage = station.Comp.Stage;
        station.Comp.Stage = SirenaReservePowerStage.Closed;
        station.Comp.Crew.Clear();

        if (stage == SirenaReservePowerStage.Granted)
            Revoke(station);
        else if (stage == SirenaReservePowerStage.Offered)
            Withdraw(station);
    }

    private void Revoke(Entity<SirenaReservePowerComponent> station)
    {
        var crew = _cfg.GetCVar(SirenaCVars.ReservePowerStopCrew);
        var stopped = 0;

        foreach (var uid in station.Comp.Fed)
        {
            if (TerminatingOrDeleted(uid) || !HasComp<BatterySelfRechargerComponent>(uid))
                continue;

            RemComp<BatterySelfRechargerComponent>(uid);
            stopped++;
        }

        station.Comp.Fed.Clear();

        if (BridgeFax(station) is { } fax)
        {
            Print(fax, "sirena-reserve-power-stop-name", Loc.GetString("sirena-reserve-power-stop",
                ("station", Name(station)),
                ("code", station.Comp.Code),
                ("crew", crew),
                ("operator", PickOperator())));
        }

        _chat.DispatchStationAnnouncement(station,
            Loc.GetString("sirena-reserve-power-stop-announcement", ("crew", crew)),
            Loc.GetString("sirena-reserve-power-sender"),
            announcementSound: new SoundCollectionSpecifier(PowerOffSound));

        _adminLog.Add(LogType.Action, LogImpact.Medium,
            $"Central Command stopped reserve power for {ToPrettyString(station):station} on {stopped} SMES, request {station.Comp.Code}");
    }

    private void Withdraw(Entity<SirenaReservePowerComponent> station)
    {
        if (BridgeFax(station) is { } fax)
        {
            Print(fax, "sirena-reserve-power-withdrawn-name", Loc.GetString("sirena-reserve-power-withdrawn",
                ("code", station.Comp.Code),
                ("crew", _cfg.GetCVar(SirenaCVars.ReservePowerStopCrew)),
                ("operator", PickOperator())));
        }

        RestoreFax(station.Comp.Fax);

        _adminLog.Add(LogType.Action, LogImpact.Low,
            $"Central Command withdrew the reserve power offer for {ToPrettyString(station):station}, request {station.Comp.Code}");
    }

    private void RestoreFax(EntityUid? fax)
    {
        if (fax is not { } uid || !TryComp<SirenaEmergencyFaxComponent>(uid, out var emergency))
            return;

        _receiver.SetNeedsPower(uid, emergency.NeededPower);
        RemComp(uid, emergency);
    }

    private EntityUid? BridgeFax(Entity<SirenaReservePowerComponent> station)
    {
        if (station.Comp.Fax is { } fax && !TerminatingOrDeleted(fax))
            return fax;

        return FindBridgeFax(station);
    }

    private void Print(EntityUid fax, string nameLoc, string content)
    {
        var printout = new FaxPrintout(content, Loc.GetString(nameLoc), null, null, CentcomStampState,
            [new StampDisplayInfo { StampedName = CentcomStampName, StampedColor = CentcomStampColor }]);

        _fax.Receive(fax, printout, Loc.GetString("sirena-reserve-power-sender"));
    }

    private string PickOperator()
    {
        return Loc.GetString(_random.Pick(_proto.Index(Operators).Values));
    }

    private void OnFaxExamined(Entity<SirenaEmergencyFaxComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange)
            args.PushMarkup(Loc.GetString("sirena-reserve-power-fax-examine"));
    }
}
