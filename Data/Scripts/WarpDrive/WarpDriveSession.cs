using VRage.Game.Components;
using Sandbox.Common.ObjectBuilders.Definitions;
using Sandbox.ModAPI;
using System.Text;
using Sandbox.ModAPI.Interfaces.Terminal;
using System.Collections.Generic;
using System;
using VRage.Game.ModAPI;
using VRage.Game;
using Sandbox.Game.Entities;
using VRage.Utils;
using Sandbox.Game;
using Sandbox.Game.EntityComponents;
using VRage.ModAPI;
using VRage.Game.Entity;
using ProtoBuf;
using VRageMath;
using System.Diagnostics;
using System.Globalization;

namespace WarpDriveMod
{
    public static class WarpSound
    {
        public static MySoundPair CruiseSpoolSound = new MySoundPair("quantum_charging", true);
        public static MySoundPair CruiseStartSound = new MySoundPair("quantum_jumpin", true);
        public static MySoundPair CruiseEndSound = new MySoundPair("quantum_jumpout", true);
        public static MySoundPair CruiseOperatingSound = new MySoundPair("FTL_LowSpeed", true);
        public static MySoundPair CruiseRampUpSound = new MySoundPair("FTL_LowSpeed_RampUp", true);
        public static MySoundPair CruiseRampDownSound = new MySoundPair("FTL_LowSpeed_RampDown", true);
        public static MySoundPair CruiseSpoolSoundProto = new MySoundPair("FSD_ProtoCharging", true);
        public static MySoundPair CruiseStartSoundProto = new MySoundPair("FSD_Proto_JumpIn", true);
        public static MySoundPair CruiseEndSoundProto = new MySoundPair("FSD_Proto_JumpOut", true);
        public static MySoundPair GravityGlideOn = new MySoundPair("glide_on", true);
        public static MySoundPair GravityGlideOff = new MySoundPair("glide_off", true);
        public static MySoundPair SpoolStop = new MySoundPair("ArcHudAntennaOff", true);
        public static MySoundPair HudBleep = new MySoundPair("ArcHudBleep", true);
        public static MySoundPair HyperspaceJump = new MySoundPair("Hyperspace_jump", true);
        public static MySoundPair FsdHyperCharge = new MySoundPair("fsd_hyper_charge", true);
        public static MySoundPair EngagingHyperspace = new MySoundPair("engaging_hyperspace", true);
        public static MySoundPair Hyperdiction = new MySoundPair("hyperdiction", false);
        public static MySoundPair InHyperspace = new MySoundPair("inHyperSpace", true);
        public static MySoundPair HoldCharge = new MySoundPair("hold_charge", true);
        public static MySoundPair SpoolDown = new MySoundPair("spool_down", true);
        public static MySoundPair EmergencyDropSound = new MySoundPair("SuperCruiseGravity", true);
        public static MySoundPair HyperdictorCharge = new MySoundPair("Hyperdictor_charge", true);
        public static MySoundPair HyperdictorEngaged = new MySoundPair("Hyperdictor_engaged", true);
        public static MySoundPair HyperdictorReactor = new MySoundPair("Hyperdictor_reactor", true);
        public static MySoundPair HyperdictorEmp = new MySoundPair("WepEmpDischarge", true);
        public static MySoundPair HyperdictorHudGlitch = new MySoundPair("HudEmpEffect", true);
    }

    [ProtoContract]
    public class ItemsMessage
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(2)]
        public long sendingPlayerID { get; set; }
    }

    [ProtoContract]
    public class SpeedMessage
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(2)]
        public double warpSpeed { get; set; }
    }

    [ProtoContract]
    public class WarpStateMessage
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(2)]
        public int state { get; set; }
        [ProtoMember(3)]
        public double speed { get; set; }
        [ProtoMember(4)]
        public int spoolTicksRemaining { get; set; }
        [ProtoMember(5)]
        public bool enemyDelay { get; set; }
        [ProtoMember(6)]
        public bool clearSpeed { get; set; }
        [ProtoMember(7)]
        public long cockpitId { get; set; }
        [ProtoMember(8)]
        public bool spoolStop { get; set; }
    }

    [ProtoContract]
    public class HyperspaceMessage
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(3)]
        public int mode { get; set; }
        [ProtoMember(4)]
        public float jumpDistanceRatio { get; set; }
        [ProtoMember(5)]
        public bool hasGpsCoords { get; set; }
        [ProtoMember(6)]
        public VRageMath.Vector3D GpsCoords { get; set; }
        [ProtoMember(7)]
        public string gpsName { get; set; }
    }

    [ProtoContract]
    public class HyperspaceStateMessage
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(2)]
        public int state { get; set; }
        [ProtoMember(3)]
        public bool emergency { get; set; }
        [ProtoMember(4)]
        public int mode { get; set; }
        [ProtoMember(5)]
        public float jumpDistanceRatio { get; set; }
        [ProtoMember(6)]
        public bool hasGpsCoords { get; set; }
        [ProtoMember(7)]
        public VRageMath.Vector3D GpsCoords { get; set; }
        [ProtoMember(8)]
        public string gpsName { get; set; }
        [ProtoMember(9)]
        public VRageMath.Vector3D Origin { get; set; }
        [ProtoMember(10)]
        public VRageMath.Vector3D Destination { get; set; }
        [ProtoMember(11)]
        public VRageMath.Vector3D Direction { get; set; }
        [ProtoMember(12)]
        public double distance { get; set; }
        [ProtoMember(13)]
        public VRageMath.Vector3D OrientationForward { get; set; }
        [ProtoMember(14)]
        public VRageMath.Vector3D OrientationUp { get; set; }
        [ProtoMember(15)]
        public long fleetLeaderGridId { get; set; }
        [ProtoMember(16)]
        public bool fleetHolding { get; set; }
        [ProtoMember(17)]
        public long triggeringPlayerId { get; set; }
        [ProtoMember(18)]
        public long elapsedTicks { get; set; }
        [ProtoMember(19)]
        public long totalTicks { get; set; }
        [ProtoMember(20)]
        public VRageMath.Vector3D AlignFromForward { get; set; }
        [ProtoMember(21)]
        public VRageMath.Vector3D AlignFromUp { get; set; }
        [ProtoMember(22)]
        public int alignTicks { get; set; }
        [ProtoMember(23)]
        public bool capital { get; set; }
        [ProtoMember(24)]
        public float transitDuration { get; set; }
    }

    [ProtoContract]
    public class HyperspaceFXMessage
    {
        [ProtoMember(1)]
        public VRageMath.Vector3D Position { get; set; }
        [ProtoMember(2)]
        public VRageMath.Vector3D Direction { get; set; }
        [ProtoMember(3)]
        public float scale { get; set; }
        [ProtoMember(4)]
        public bool isArrival { get; set; }
        [ProtoMember(6)]
        public float speed { get; set; }
        [ProtoMember(7)]
        public bool isArrivalLead { get; set; }
    }

    [ProtoContract]
    public class HyperdictorToggleMessage
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(2)]
        public int setting { get; set; }
        [ProtoMember(3)]
        public int value { get; set; }
    }

    [ProtoContract]
    public class HyperdictorSyncMessage
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(2)]
        public int state { get; set; }
        [ProtoMember(3)]
        public float storedMWh { get; set; }
        [ProtoMember(4)]
        public int startupTicksLeft { get; set; }
        [ProtoMember(5)]
        public int chargeMode { get; set; }
        [ProtoMember(6)]
        public bool chargingEnabled { get; set; }
        [ProtoMember(7)]
        public bool activeOn { get; set; }
        [ProtoMember(8)]
        public bool highField { get; set; }
    }

    [ProtoContract]
    public class CruiseTrailEntry
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(2)]
        public Vector3D Position { get; set; }
        [ProtoMember(3)]
        public Vector3D Forward { get; set; }
        [ProtoMember(5)]
        public float speedPt { get; set; }
        [ProtoMember(6)]
        public bool small { get; set; }
    }

    [ProtoContract]
    public class CruiseTrailMessage
    {
        [ProtoMember(1)]
        public List<CruiseTrailEntry> Ships { get; set; }
    }

    [ProtoContract]
    public class FsdCapSyncMessage
    {
        [ProtoMember(1)]
        public long entityId { get; set; }
        [ProtoMember(2)]
        public float storedMWh { get; set; }
        [ProtoMember(3)]
        public int chargeMode { get; set; }
        [ProtoMember(4)]
        public bool chargingEnabled { get; set; }
        [ProtoMember(5)]
        public bool hasChargeSettings { get; set; }
        [ProtoMember(6)]
        public float rangeRatio { get; set; }
        [ProtoMember(7)]
        public bool hasRange { get; set; }
    }

    [ProtoContract]
    public class HyperdictionSequenceMessage
    {
        [ProtoMember(1)]
        public int kind { get; set; }
        [ProtoMember(2)]
        public long victimGridEntityId { get; set; }
        [ProtoMember(3)]
        public long hyperdictorBlockEntityId { get; set; }
        [ProtoMember(4)]
        public int randomSeed { get; set; }
        [ProtoMember(5)]
        public Vector3D DropPosition { get; set; }
    }

    [MySessionComponentDescriptor(MyUpdateOrder.Simulation)]
    public class WarpDriveSession : MySessionComponentBase
    {
        public static WarpDriveSession instance;
        public HyperdictionSession hyperdictionSession { get; private set; }
        public Random rand { get; private set; } = new Random();
        public long runtime { get; private set; } = 0;

        private readonly List<WarpSystem> warpSystems = new List<WarpSystem>();
        private readonly List<WarpSystem> newSystems = new List<WarpSystem>();
        private readonly Queue<HeatSink> exposureQueue = new Queue<HeatSink>();
        private readonly List<IMyPlayer> playerList = new List<IMyPlayer>();
        private bool _controlInit = false;
        public const ushort warpTogglePacket = 4374;
        public const ushort warpSpeedPacket = 4378;
        public const ushort warpConfigPacket = 4389;
        public const ushort warpStatePacket = 4375;
        public const ushort debugProxPacket = 4376;
        public const ushort hyperspaceTogglePacket = 4390;
        public const ushort hyperspaceFXPacket = 4391;
        public const ushort fleetJumpPacket = 4392;
        public const ushort hyperdictorTogglePacket = 4393;
        public const ushort hyperdictorSyncPacket = 4394;
        public const ushort hyperdictionSequencePacket = 4395;
        public const ushort fsdCapSyncPacket = 4396;
        public const ushort hyperspaceStatePacket = 4397;
        public const ushort hudEventPacket = 4398;
        public const ushort cruiseTrailPacket = 4399;
        public const ushort fsdChargeSettingsPacket = 4400;
        public const ushort jumpSignaturePacket = 4401;
        public bool debugDraw;
        public bool debugProx = true;
        private readonly MyStringId debugRayMaterial = MyStringId.GetOrCompute("Square");

        public readonly HashSet<HyperspaceSystem> HyperspaceSystems = new HashSet<HyperspaceSystem>();
        public readonly HashSet<CapitalFSD> CapitalFSDSystems = new HashSet<CapitalFSD>();
        private readonly List<HyperspaceSystem> TempHyperspaceList = new List<HyperspaceSystem>();
        private readonly List<CapitalFSD> TempCapitalFSDList = new List<CapitalFSD>();

        public HyperspaceSystem GetGridHyperspace(long gridEntityId)
        {
            foreach (var hs in HyperspaceSystems)
            {
                if (hs.gridSystem?.mainGrid?.EntityId == gridEntityId)
                    return hs;
            }
            return null;
        }

        public CapitalFSD GetGridCapitalFSD(long gridEntityId)
        {
            foreach (var cap in CapitalFSDSystems)
            {
                if (cap.gridSystem?.mainGrid?.EntityId == gridEntityId)
                    return cap;
            }
            return null;
        }

        public WarpDriveSession()
        {
            instance = this;
        }
        
        public override void BeforeStart()
        {
            base.BeforeStart();

            try
            {
                Settings.GetShared();
                HyperdriveSystem.LoadJumpSignatureSettings();

                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(warpConfigPacket, ReceiveWarpConfig);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(debugProxPacket, ReceiveDebugProx);

                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(hyperdictorTogglePacket, ReceiveHyperdictorToggle);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(hyperdictorSyncPacket, ReceiveHyperdictorSync);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(hyperdictionSequencePacket, ReceiveHyperdictionSequence);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(fsdCapSyncPacket, ReceiveFsdCapSync);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(fsdChargeSettingsPacket, ReceiveFsdChargeSettings);

                if (!MyAPIGateway.Utilities.IsDedicated)
                {
                    MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(hudEventPacket, ReceiveHudEvent);
                    MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(cruiseTrailPacket, ReceiveCruiseTrail);
                    MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(jumpSignaturePacket, ReceiveJumpSignature);
                }

                MyVisualScriptLogicProvider.PlayerLeftCockpit += PlayerLeftCockpit;

                if (MyAPIGateway.Multiplayer.IsServer)
                    MyVisualScriptLogicProvider.PlayerDisconnected += PlayerDisconnected;

                if (!MyAPIGateway.Utilities.IsDedicated && !MyAPIGateway.Multiplayer.IsServer)
                    RequestConfig();

                if (!MyAPIGateway.Utilities.IsDedicated)
                    MyAPIGateway.Utilities.MessageEntered += CommandRecieved;

                HyperspaceSunManager.instance.Init(ModContext?.ModPath);
                hyperdictionSession = new HyperdictionSession();

                FsdHud.Init();
            }
            catch (Exception)
            {
            }
        }

        private void ReceiveCruiseTrail(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (fromServer)
                CruiseTrailRelay.Receive(data, runtime);
        }

        private void ReceiveHudEvent(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (fromServer)
                HudEvents.Receive(data);
        }

        private void ReceiveJumpSignature(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (fromServer)
                HyperdriveSystem.JumpSignatureDetected();
        }

        public void InitJumpControl()
        {
            if (instance == null || _controlInit)
                return;

            _controlInit = true;

                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(warpTogglePacket, ReceiveToggleWarp);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(warpSpeedPacket, ReceiveWarpSpeed);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(warpStatePacket, ReceiveWarpState);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(hyperspaceTogglePacket, ReceiveToggleHyperspace);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(hyperspaceFXPacket, ReceiveHyperspaceFX);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(hyperspaceStatePacket, ReceiveHyperspaceState);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(fleetJumpPacket, ReceiveFleetJump);

            if (MyAPIGateway.Multiplayer.IsServer)
                MyAPIGateway.Session.DamageSystem.RegisterBeforeDamageHandler(0, (object target, ref MyDamageInformation info) => WarpSystem.PlayerO2DamagePause(target, ref info, warpSystems));

            if (MyAPIGateway.Utilities.IsDedicated)
                return;

            Action<IMyTerminalBlock> toggle = TransmitToggleWarp;
            if (MyAPIGateway.Multiplayer.IsServer)
                toggle = ToggleWarp;

                IMyTerminalAction startWarp = MyAPIGateway.TerminalControls.CreateAction<IMyUpgradeModule>("ToggleWarp");
                startWarp.Enabled = IsWarpDrive;
                startWarp.Name = new StringBuilder("Toggle Supercruise");
                startWarp.Action = toggle;
                startWarp.Writer = (b, sb) => sb.Append("Cruise");
                startWarp.Icon = "Textures\\GUI\\Icons\\Actions\\Toggle.dds";
                MyAPIGateway.TerminalControls.AddAction<IMyUpgradeModule>(startWarp);

                IMyTerminalControlButton startWarpBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, IMyUpgradeModule>("StartWarpBtn");
                startWarpBtn.Tooltip = MyStringId.GetOrCompute("Activates/deactivates the FSD's Supercruise mode");
                startWarpBtn.Title = MyStringId.GetOrCompute("Toggle Supercruise");
                startWarpBtn.Enabled = IsWarpDrive;
                startWarpBtn.Visible = IsWarpDrive;
                startWarpBtn.SupportsMultipleBlocks = false;
                startWarpBtn.Action = toggle;
                MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(startWarpBtn);

                IMyTerminalControlProperty<bool> inWarp = MyAPIGateway.TerminalControls.CreateProperty<bool, IMyUpgradeModule>("WarpStatus");
                inWarp.Enabled = IsWarpDrive;
                inWarp.Visible = IsWarpDrive;
                inWarp.SupportsMultipleBlocks = false;
                inWarp.Setter = SetWarpStatus;
                inWarp.Getter = GetWarpStatus;
                MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(inWarp);

                HyperspaceControls.RegisterControls();
        }

        private bool GetWarpStatus(IMyTerminalBlock block)
        {
            WarpDrive drive = block?.GameLogic?.GetAs<WarpDrive>();

            return HasValidSystem(drive) && drive.supportsSupercruise && drive.warpSystem.warpState != WarpSystem.State.idle;
        }

        private void SetWarpStatus(IMyTerminalBlock block, bool state)
        {
            WarpDrive drive = block?.GameLogic?.GetAs<WarpDrive>();
            if (!HasValidSystem(drive) || !MyAPIGateway.Multiplayer.IsServer || !drive.supportsSupercruise)
                return;

            if (state != (drive.warpSystem.warpState != WarpSystem.State.idle))
                drive.warpSystem.RequestToggle(drive, null);
        }

        private IMyPlayer GetPlayer(ulong steamId)
        {
            playerList.Clear();
            MyAPIGateway.Players.GetPlayers(playerList, p => p.SteamUserId == steamId);
            return playerList.Count > 0 ? playerList[0] : null;
        }

        private static WarpDrive GetDrive(long entityId)
        {
            IMyEntity entity;
            return MyAPIGateway.Entities.TryGetEntityById(entityId, out entity) ? (entity as IMyFunctionalBlock)?.GameLogic?.GetAs<WarpDrive>() : null;
        }

        private void ReceiveToggleWarp(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!MyAPIGateway.Multiplayer.IsServer)
                return;

            var message = MyAPIGateway.Utilities.SerializeFromBinary<ItemsMessage>(data);
            if (message == null)
                return;

            WarpDrive drive = GetDrive(message.entityId);
            if (drive == null || !drive.supportsSupercruise)
                return;

            WarpSystem system = RefreshSystem(drive);
            if (system == null)
                    return;

            IMyPlayer player = GetPlayer(sender);
            if (player == null)
                return;

            system.RequestToggle(drive, player);
        }

        private void ReceiveToggleHyperspace(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!MyAPIGateway.Multiplayer.IsServer)
                return;

            var message = MyAPIGateway.Utilities.SerializeFromBinary<HyperspaceMessage>(data);
            if (message == null)
                return;

            IMyEntity entity;
            if (!MyAPIGateway.Entities.TryGetEntityById(message.entityId, out entity))
                return;

            var block = entity as IMyTerminalBlock;
            WarpDrive drive = block?.GameLogic?.GetAs<WarpDrive>() ?? (block != null ? HyperspaceControls.GetWarpDrive(block) : null);
            IMyPlayer player = GetPlayer(sender);
            if (drive == null || player == null)
                return;

            var pressed = new HyperspaceControls.HyperspaceAdapter(drive);
            if (pressed.hs != null)
            {
                if (drive.hyperspace.state == HyperspaceSystem.HyperState.idle)
                {
                    drive.hyperspace.mode = (HyperspaceSystem.JumpMode)message.mode;
                    drive.hyperspace.jumpDistanceRatio = message.jumpDistanceRatio;
                    drive.hyperspace.SelectedGpsCoords = message.hasGpsCoords ? (Vector3D?)message.GpsCoords : null;
                    drive.hyperspace.selectedGpsName = message.hasGpsCoords ? message.gpsName ?? string.Empty : string.Empty;
                }
                drive.hyperspace.TriggerJump(player.IdentityId);
            }
            else if (pressed.cap != null)
            {
                if (drive.capitalFSD.state == CapitalFSD.CapState.idle)
                {
                    drive.capitalFSD.mode = (HyperspaceSystem.JumpMode)message.mode;
                    drive.capitalFSD.jumpDistanceRatio = message.jumpDistanceRatio;
                    drive.capitalFSD.SelectedGpsCoords = message.hasGpsCoords ? (Vector3D?)message.GpsCoords : null;
                    drive.capitalFSD.selectedGpsName = message.hasGpsCoords ? message.gpsName ?? string.Empty : string.Empty;
                }
                drive.capitalFSD.TriggerJump(player.IdentityId);
            }
        }

        private void ReceiveHyperspaceState(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!fromServer || MyAPIGateway.Multiplayer.IsServer)
                return;

            var message = MyAPIGateway.Utilities.SerializeFromBinary<HyperspaceStateMessage>(data);
            WarpDrive drive = message != null ? GetDrive(message.entityId) : null;
            if (message != null && message.capital)
                drive?.capitalFSD?.ApplyServerState(message);
            else
                drive?.hyperspace?.ApplyServerState(message);
        }

        private void ReceiveHyperspaceFX(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!fromServer)
                return;

            var msg = MyAPIGateway.Utilities.SerializeFromBinary<HyperspaceFXMessage>(data);
            if (msg == null) return;

            if (MyAPIGateway.Session?.Camera != null)
            {
                double distSq = VRageMath.Vector3D.DistanceSquared(msg.Position, MyAPIGateway.Session.Camera.Position);
                if (distSq <= 50000.0 * 50000.0)
                {
                    if (msg.isArrival)
                    {
                        if (msg.isArrivalLead)
                            HyperspaceSystem.SpawnGlobalArrivalLeadFX(msg.Position, msg.Direction, msg.scale, msg.speed);
                        else
                            HyperspaceSystem.SpawnGlobalArrivalFX(msg.Position, msg.Direction, msg.scale);
                    }
                    else
                    {
                        HyperspaceSystem.SpawnGlobalOriginFX(msg.Position, msg.Direction, msg.scale, msg.speed);
                    }
                }
            }
        }

        private void ReceiveFleetJump(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            var msg = MyAPIGateway.Utilities.SerializeFromBinary<FleetJumpMessage>(data);
            if (msg == null) return;

            if (MyAPIGateway.Multiplayer.IsServer)
            {
                IMyPlayer player = GetPlayer(sender);
                if (player == null)
                    return;
                msg.sendingPlayerId = player.IdentityId;
            }
            else if (!fromServer)
                return;

            FleetJumpSystem.HandleNetworkMessage(msg);
        }

        public void TransmitToggleWarp(IMyTerminalBlock block)
        {
            var player = MyAPIGateway.Session?.Player;

            if (!IsWarpDrive(block) || player == null)
                return;

            MyAPIGateway.Multiplayer.SendMessageToServer(warpTogglePacket,
                message: MyAPIGateway.Utilities.SerializeToBinary(new ItemsMessage
                {
                    entityId = block.EntityId,
                    sendingPlayerID = player.IdentityId
                }));
        }

        private void ReceiveWarpState(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!fromServer || MyAPIGateway.Multiplayer.IsServer)
                return;

            var message = MyAPIGateway.Utilities.SerializeFromBinary<WarpStateMessage>(data);
            if (message == null)
                return;

            WarpDrive drive = GetDrive(message.entityId);
            WarpSystem system = RefreshSystem(drive);
            if (system == null)
                return;

            system.ApplyState(drive, message);
        }

        private void ReceiveWarpSpeed(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            var message = MyAPIGateway.Utilities.SerializeFromBinary<SpeedMessage>(data);
            if (message == null)
                return;

            WarpDrive drive = GetDrive(message.entityId);

            if (!HasValidSystem(drive))
                return;

            if (MyAPIGateway.Multiplayer.IsServer)
            {
                if (!fromServer)
                    drive.warpSystem.ReadClientSpeedInput(drive, GetPlayer(sender), message.warpSpeed);
            }
            else if (fromServer)
            {
                drive.warpSystem.ApplyServerSpeed(message.warpSpeed);
            }
        }

        public void TransmitWarpSpeed(IMyFunctionalBlock warpBlock, int direction)
        {
            if (!IsWarpDrive(warpBlock))
                return;

            MyAPIGateway.Multiplayer.SendMessageToServer(warpSpeedPacket,
                message: MyAPIGateway.Utilities.SerializeToBinary(new SpeedMessage
                {
                    entityId = warpBlock.EntityId,
                    warpSpeed = direction
                }));
        }

        private void ReceiveWarpConfig(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            var message = MyAPIGateway.Utilities.SerializeFromBinary<Settings>(data);
            if (message == null)
                return;

                if (MyAPIGateway.Utilities.IsDedicated || MyAPIGateway.Multiplayer.IsServer)
                {
                if (!fromServer)
                    MyAPIGateway.Multiplayer.SendMessageTo(warpConfigPacket,
                        message: MyAPIGateway.Utilities.SerializeToBinary(Settings.GetShared()), recipient: sender);
            }
            else if (fromServer)
            {
                Settings.GetShared().CopyFrom(message);
            }
        }

        public void RequestConfig()
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(warpConfigPacket,
                message: MyAPIGateway.Utilities.SerializeToBinary(new Settings()));
        }

        private void PlayerDisconnected(long playerId)
        {
            foreach (WarpSystem s in warpSystems)
                s?.PilotDisconnected(playerId);
        }

        private void PlayerLeftCockpit(string entityName, long playerId, string gridName)
        {
            if (!MyAPIGateway.Multiplayer.IsServer)
                return;

            foreach (WarpSystem s in warpSystems)
            {
                if (s != null && s.OccupantLeft(playerId))
                    return;
            }

            long cockpitId;
            if (!long.TryParse(entityName, out cockpitId))
                return;

            var cockpit = MyAPIGateway.Entities.GetEntityById(cockpitId) as IMyShipController;
            var cockpitGrid = cockpit?.CubeGrid as MyCubeGrid;
            if (cockpitGrid == null)
                return;

            WarpSystem system = GetGridWarpSystem(cockpitGrid);
            if (system == null || !system.valid || system.warpState == WarpSystem.State.idle)
                return;

            system.PilotLeft(cockpit);
        }

        private void CommandRecieved(string messageText, ref bool sendToOthers)
        {
            string[] words = messageText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || !words[0].Equals("/FSD", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;

            string setting = words.Length > 1 ? words[1].ToLowerInvariant() : "";
            if (setting == "hud")
            {
                HandleHudCommand(words);
                return;
            }

            if (setting != "debugdraw" && setting != "debugprox" && setting != "debugperf")
            {
                MyAPIGateway.Utilities.ShowMessage("FSD", "Invalid command");
                return;
            }

            bool state;
            if (words.Length != 3 || !bool.TryParse(words[2], out state))
            {
                MyAPIGateway.Utilities.ShowMessage("FSD", "Invalid bool");
                return;
            }

            if (setting == "debugperf")
            {
                if (state)
                {
                    FsdPerf.Start();
                    MyAPIGateway.Utilities.ShowMessage("FSD", "DebugPerf set to true");
                    return;
                }

                int busy = 0;
                foreach (var hs in HyperspaceSystems)
                {
                    if (hs != null && hs.state != HyperspaceSystem.HyperState.idle)
                        busy++;
                }
                MyAPIGateway.Utilities.ShowMessage("FSD", FsdPerf.Report(busy, HyperspaceSystems.Count));
                FsdPerf.enabled = false;
                return;
            }

            if (setting == "debugdraw")
            {
                if (!MyAPIGateway.Multiplayer.IsServer)
                {
                    MyAPIGateway.Utilities.ShowMessage("FSD", "Unable to change debug settings. Player is not host!");
                    return;
                }

                debugDraw = state;
            }
            else
            {
                if (MyAPIGateway.Session.PromoteLevel < MyPromoteLevel.Admin)
                {
                    MyAPIGateway.Utilities.ShowMessage("FSD", "Unable to change DebugProx. Player is not admin!");
                    return;
                }

                if (MyAPIGateway.Multiplayer.IsServer)
                debugProx = state;
                else
                    MyAPIGateway.Multiplayer.SendMessageToServer(debugProxPacket, new[] { state ? (byte)1 : (byte)0 });
            }

            MyAPIGateway.Utilities.ShowMessage("FSD", (setting == "debugdraw" ? "DebugDraw" : "DebugProx") + " set to " + (state ? "true" : "false"));
        }

        private static void HandleHudCommand(string[] words)
        {
            const string usage = "Usage: /fsd hud on|off | scale 0.6-1.5 | opacity 0.2-1 | ping on|off | fx on|off | reset";

            HudSettings s = HudSettings.Current;
            string sub = words.Length > 2 ? words[2].ToLowerInvariant() : "";
            string arg = words.Length > 3 ? words[3].Replace(',', '.') : "";
            string reply;
            float number;
            bool flag;

            switch (sub)
            {
                case "on":
                    s.Enabled = true;
                    reply = "HUD on";
                    break;
                case "off":
                    s.Enabled = false;
                    reply = "HUD off (its warnings are hidden too)";
                    break;
                case "scale":
                    if (!float.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number))
                    {
                        MyAPIGateway.Utilities.ShowMessage("FSD", usage);
                        return;
                    }
                    s.Scale = MathHelper.Clamp(number, 0.6f, 1.5f);
                    reply = "HUD scale " + s.Scale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "opacity":
                    if (!float.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number))
                    {
                        MyAPIGateway.Utilities.ShowMessage("FSD", usage);
                        return;
                    }
                    s.Opacity = MathHelper.Clamp(number, 0.2f, 1f);
                    reply = "HUD opacity " + s.Opacity.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "ping":
                    if (arg == "on" || arg == "off")
                        flag = arg == "on";
                    else if (!bool.TryParse(arg, out flag))
                    {
                        MyAPIGateway.Utilities.ShowMessage("FSD", usage);
                        return;
                    }
                    s.Ping = flag;
                    reply = "HUD sounds (pings and cues) " + (flag ? "on" : "off");
                    break;
                case "fx":
                    if (arg == "on" || arg == "off")
                        flag = arg == "on";
                    else if (!bool.TryParse(arg, out flag))
                    {
                        MyAPIGateway.Utilities.ShowMessage("FSD", usage);
                        return;
                    }
                    s.Effects = flag;
                    reply = "Screen effects " + (flag ? "on" : "off");
                    break;
                case "reset":
                    s.Reset();
                    reply = "HUD settings reset";
                    break;
                default:
                    MyAPIGateway.Utilities.ShowMessage("FSD", usage);
                    return;
            }

            HudSettings.Save();
            MyAPIGateway.Utilities.ShowMessage("FSD", reply);
        }

        private void ReceiveDebugProx(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (MyAPIGateway.Multiplayer.IsServer && data.Length == 1 && MyAPIGateway.Session.GetUserPromoteLevel(sender) >= MyPromoteLevel.Admin)
                debugProx = data[0] == 1;
        }

        private bool IsWarpDrive(IMyTerminalBlock block)
        {
            var drive = block?.GameLogic?.GetAs<WarpDrive>();
            return drive != null && drive.supportsSupercruise;
        }

        public void QueueExposureCheck(HeatSink heatSink)
        {
            if (heatSink == null || heatSink.exposureQueued)
                return;

            heatSink.exposureQueued = true;
            exposureQueue.Enqueue(heatSink);
        }

        public override void Simulate()
        {
            runtime++;
            WarpDrive.debugDraw.Clear();

            if (debugDraw)
            {
                IMyShipController localSeat = MyAPIGateway.Session.Player?.Character?.Parent as IMyShipController;
                WarpSystem localSystem = GetGridWarpSystem(localSeat?.CubeGrid as MyCubeGrid);
                if (localSystem != null && localSystem.valid && localSystem.warpState != WarpSystem.State.active)
                    WarpDrive.ProximityDanger(localSystem.grid.FindWorldMatrix(localSystem.controlSeat ?? localSeat), localSystem.grid, 0, true);
            }

                int budget = Math.Max(1, (exposureQueue.Count + 119) / 120); //rate limiting for grids with tons of sinks
                while (budget-- > 0 && exposureQueue.Count > 0)
                {
                    HeatSink heatSink = exposureQueue.Dequeue();
                    heatSink.exposureQueued = false;

                if (heatSink.block != null && !heatSink.block.MarkedForClose)
                    heatSink.ExposureCheck();
            }

            long perf = FsdPerf.Begin();
            for (int i = warpSystems.Count - 1; i >= 0; i--)
            {
                WarpSystem s = warpSystems[i];

                if (s.isSleeping && (runtime + s.id) % 300 != 0) //sleepy bois resync every 5s
                    continue;

                if (s.valid)
                {
                    if (!s.isSleeping)
                    s.UpdateBeforeSimulation();
                }
                else
                    warpSystems.RemoveAtFast(i);
            }

                foreach (WarpSystem s in newSystems)
                {
                    if (!warpSystems.Contains(s))
                        warpSystems.Add(s);
                }

                newSystems.Clear();
            CruiseTrailRelay.ServerUpdate(warpSystems, runtime);
            FsdPerf.End(FsdPerf.Section.supercruise, perf);

            perf = FsdPerf.Begin();
            if (HyperspaceSystems.Count > 0)
            {
                TempHyperspaceList.Clear();
                TempHyperspaceList.AddRange(HyperspaceSystems);
                for (int i = 0; i < TempHyperspaceList.Count; i++)
                {
                    var hs = TempHyperspaceList[i];
                    if (hs != null)
                        hs.UpdateSimulationTick();
                }
                TempHyperspaceList.Clear();
            }
            FsdPerf.End(FsdPerf.Section.hyperspace, perf);

            perf = FsdPerf.Begin();
            if (CapitalFSDSystems.Count > 0)
            {
                TempCapitalFSDList.Clear();
                TempCapitalFSDList.AddRange(CapitalFSDSystems);
                for (int i = 0; i < TempCapitalFSDList.Count; i++)
                {
                    var cap = TempCapitalFSDList[i];
                    if (cap != null)
                        cap.Update();
                }
                TempCapitalFSDList.Clear();
            }
            FsdPerf.End(FsdPerf.Section.capital, perf);

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                HyperspaceSunManager.instance.UpdateSimulation();
            }

            perf = FsdPerf.Begin();
            hyperdictionSession?.UpdateSimulation();
            FsdPerf.End(FsdPerf.Section.hyperdiction, perf);

            if (MyAPIGateway.Multiplayer.IsServer)
                HyperdriveSystem.UpdateJumpSignatures();
        }

        public override void Draw()
        {
            if (MyAPIGateway.Utilities.IsDedicated)
                return;

            foreach (WarpSystem s in warpSystems)
                s.Draw();
            CruiseTrailRelay.Draw(runtime);

            long hudPerf = FsdPerf.Begin();
            FsdHud.Update();
            FsdPerf.End(FsdPerf.Section.hud, hudPerf);

            if (debugDraw)
            {
            Vector4 color = Color.Yellow;
            foreach (LineD ray in WarpDrive.debugDraw)
                MySimpleObjectDraw.DrawLine(ray.From, ray.To, debugRayMaterial, ref color, 0.5f);
        }
        }

        public WarpSystem GetGridWarpSystem(MyCubeGrid grid)
        {
            if (grid == null)
                return null;

            return FindGridSystem(warpSystems, grid) ?? FindGridSystem(newSystems, grid);
        }

        private static WarpSystem FindGridSystem(List<WarpSystem> systems, MyCubeGrid grid)
        {
            foreach (WarpSystem s in systems)
            {
                if (s?.grid != null && s.grid.Contains(grid))
                    return s;
            }

            return null;
        }

        public WarpSystem GetWarpSystem(WarpDrive drive)
        {
            if (HasValidSystem(drive))
                return drive.warpSystem;

            foreach (WarpSystem s in warpSystems)
            {
                if (s != null && s.valid && s.Contains(drive))
                    return s;
            }

            foreach (WarpSystem s in newSystems)
            {
                if (s != null && s.Contains(drive))
                    return s;
            }

            WarpSystem newSystem = new WarpSystem(drive);

            if (newSystem.grid == null)
                return null;

            if (!newSystems.Contains(newSystem))
                newSystems.Add(newSystem);

            return newSystem;
        }

        private WarpSystem RefreshSystem(WarpDrive drive)
        {
            if (drive?.block == null || drive.block.MarkedForClose)
                return null;

            if (drive.warpSystem?.grid != null && drive.warpSystem.grid.IsValid(true))
                return drive.warpSystem;

            WarpSystem system = GetWarpSystem(drive);
            if (system == null || !system.valid)
                return null;

            drive.SetWarpSystem(system);
            return system;
        }

        private void ToggleWarp(IMyTerminalBlock block)
        {
            WarpDrive drive = block?.GameLogic?.GetAs<WarpDrive>();
            if (drive == null || !drive.supportsSupercruise)
                return;

            WarpSystem system = RefreshSystem(drive);
            if (system == null)
                return;

            system.RequestToggle(drive, MyAPIGateway.Session?.Player);
        }

        private bool HasValidSystem(WarpDrive drive)
        {
            return drive?.warpSystem != null && drive.warpSystem.valid;
        }

        private void ReceiveHyperdictorToggle(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            var msg = MyAPIGateway.Utilities.SerializeFromBinary<HyperdictorToggleMessage>(data);
            if (msg != null)
                hyperdictionSession?.HandleToggleMessage(msg, sender);
        }

        private void ReceiveHyperdictorSync(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            var msg = MyAPIGateway.Utilities.SerializeFromBinary<HyperdictorSyncMessage>(data);
            if (msg != null)
                hyperdictionSession?.HandleSyncMessage(msg);
        }

        private void ReceiveFsdCapSync(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!fromServer)
                return;

            var msg = MyAPIGateway.Utilities.SerializeFromBinary<FsdCapSyncMessage>(data);
            if (msg != null)
                WarpDrive.Find(msg.entityId)?.ApplyCapacitorSync(msg);
        }

        private void ReceiveFsdChargeSettings(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!MyAPIGateway.Multiplayer.IsServer)
                return;

            var msg = MyAPIGateway.Utilities.SerializeFromBinary<FsdCapSyncMessage>(data);
            WarpDrive drive = msg != null ? WarpDrive.Find(msg.entityId) : null;
            if (drive?.block == null || !drive.usesEnergyStore)
                return;

            long playerId = MyAPIGateway.Players.TryGetIdentityId(sender);
            if (playerId == 0L || !drive.block.HasPlayerAccess(playerId))
                return;

            if (msg.hasChargeSettings)
                drive.SetChargeSettings(msg.chargeMode, msg.chargingEnabled);
            if (msg.hasRange)
                drive.rangeRatio = MathHelper.Clamp(msg.rangeRatio, 0f, 1f);
        }

        private void ReceiveHyperdictionSequence(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            var msg = MyAPIGateway.Utilities.SerializeFromBinary<HyperdictionSequenceMessage>(data);
            if (msg != null)
                hyperdictionSession?.HandleClientSequenceMessage(msg);
        }

        protected override void UnloadData()
        {
            try
            {
                if (instance == null)
                    return;

                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(warpTogglePacket, ReceiveToggleWarp);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(warpSpeedPacket, ReceiveWarpSpeed);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(warpStatePacket, ReceiveWarpState);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(warpConfigPacket, ReceiveWarpConfig);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(debugProxPacket, ReceiveDebugProx);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(hyperspaceTogglePacket, ReceiveToggleHyperspace);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(hyperspaceFXPacket, ReceiveHyperspaceFX);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(hyperspaceStatePacket, ReceiveHyperspaceState);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(fleetJumpPacket, ReceiveFleetJump);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(hyperdictorTogglePacket, ReceiveHyperdictorToggle);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(hyperdictorSyncPacket, ReceiveHyperdictorSync);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(hyperdictionSequencePacket, ReceiveHyperdictionSequence);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(fsdCapSyncPacket, ReceiveFsdCapSync);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(fsdChargeSettingsPacket, ReceiveFsdChargeSettings);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(hudEventPacket, ReceiveHudEvent);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(cruiseTrailPacket, ReceiveCruiseTrail);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(jumpSignaturePacket, ReceiveJumpSignature);
                CruiseTrailRelay.Clear();
                FsdHud.Close();

                HyperspaceSystems.Clear();
                CapitalFSDSystems.Clear();
                hyperdictionSession?.Close();

                MyVisualScriptLogicProvider.PlayerLeftCockpit -= PlayerLeftCockpit;
                MyVisualScriptLogicProvider.PlayerDisconnected -= PlayerDisconnected;
                MyAPIGateway.Utilities.MessageEntered -= CommandRecieved;

                exposureQueue.Clear();

                foreach (WarpSystem s in warpSystems)
                    MyAPIGateway.Session?.OxygenProviderSystem?.RemoveOxygenGenerator(s);

                Settings.instance = null;
                HeatSink.heatEnabled = true;

                HyperspaceSunManager.instance.Unload();
                FleetJumpSystem.Unload();
                HyperdictionRules.Unload();
                HyperspaceSystem.Unload();
                WarpDrive.Unload();
                WarpSystem.Unload();
                HudEvents.Unload();

                instance = null;

                base.UnloadData();
            }
            catch { }
        }
    }

    public static class NetAuthority
    {
        public static bool isAuthority { get { return MyAPIGateway.Multiplayer.IsServer || !MyAPIGateway.Multiplayer.MultiplayerActive; } }
    }

    public static class LocalView
    {
        public static bool isOnboardCamera
        {
            get
            {
                var session = MyAPIGateway.Session;
                if (session == null || session.IsCameraUserControlledSpectator)
                    return false;

                var controller = session.CameraController;
                return controller is Sandbox.ModAPI.Ingame.IMyShipController
                    || controller is Sandbox.ModAPI.Ingame.IMyLargeTurretBase
                    || controller is VRage.Game.ModAPI.IMyCharacter
                    || controller is Sandbox.ModAPI.Ingame.IMyCameraBlock;
            }
        }
    }

    public static class ShakeShaper
    {
        public static float Natural(float magnitude, float seed)
        {
            if (magnitude <= 0.001f || MyAPIGateway.Session == null)
                return magnitude;

            double t = MyAPIGateway.Session.GameplayFrameCounter / 60.0 + seed * 17.0;

            double gust = 0.50 * Math.Sin(0.83 * t + seed) + 0.30 * Math.Sin(2.17 * t + 2.1 * seed) + 0.20 * Math.Sin(5.3 * t + 0.7 * seed);
            double tremble = Math.Sin(11.3 * t + 1.3 * seed) * Math.Sin(7.9 * t);
            double factor = 1.0 + 0.30 * gust + 0.12 * tremble;

            const double slot = 1.9;
            long idx = (long)Math.Floor(t / slot);
            for (long i = idx - 1; i <= idx; i++)
            {
                uint h = Hash((uint)(i * 2654435761L + (long)(seed * 1000f)));
                if ((h & 0xFF) > 85) continue;
                double start = i * slot + ((h >> 8) & 0xFF) / 255.0 * (slot * 0.8);
                double age = t - start;
                if (age < 0.0 || age > 1.2) continue;
                double amp = 0.25 + 0.25 * (((h >> 16) & 0xFF) / 255.0);
                factor += amp * (1.0 - Math.Exp(-age * 40.0)) * Math.Exp(-age * 5.0);
            }

            return (float)(magnitude * Math.Max(0.4, factor));
        }

        public static float EaseGravity(float ratio)
        {
            ratio = MathHelper.Clamp(ratio, 0f, 1f);
            return ratio * ratio * (3f - 2f * ratio) * 0.5f + ratio * ratio * 0.5f;
        }

        private static uint Hash(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352d;
            x ^= x >> 15; x *= 0x846ca68b;
            x ^= x >> 16;
            return x;
        }
    }

    public static class FsdPerf
    {
        public enum Section
        {
            supercruise,
            hyperspace,
            capital,
            hyperdiction,
            hud,
            transitPower,
            transitPlanet,
            transitMove,
            transitZero,
            transitFx,
            transitPilot,
            count
        }

        public static bool enabled;

        private static readonly string[] Names = { "Supercruise systems", "Hyperspace jumps", "Capital FSD", "Hyperdiction", "HUD (draw)",
            "  transit: power scan", "  transit: planet check", "  transit: teleport", "  transit: zero speed", "  transit: effects", "  transit: pilot check" };
        private static readonly double[] Average = new double[(int)Section.count];
        private static readonly double[] Peak = new double[(int)Section.count];
        private static readonly double[] Pending = new double[(int)Section.count];

        public static void Start()
        {
            for (int i = 0; i < (int)Section.count; i++)
            {
                Average[i] = 0.0;
                Peak[i] = 0.0;
                Pending[i] = 0.0;
            }
            enabled = true;
        }

        public static long Begin()
        {
            return enabled ? Stopwatch.GetTimestamp() : 0L;
        }

        public static void End(Section section, long start)
        {
            if (start == 0L)
                return;

            double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            int i = (int)section;
            if (i > (int)Section.hud)
            {
                Pending[i] += ms;
                return;
            }

            Smooth(i, ms);
            if (section == Section.hyperspace)
            {
                for (int j = (int)Section.hud + 1; j < (int)Section.count; j++)
                {
                    Smooth(j, Pending[j]);
                    Pending[j] = 0.0;
                }
            }
        }

        private static void Smooth(int i, double ms)
        {
            Average[i] = Average[i] * 0.98 + ms * 0.02;
            Peak[i] = ms > Peak[i] ? ms : Peak[i] * 0.995;
        }

        public static string Report(int hyperspaceActive, int hyperspaceTotal)
        {
            var sb = new StringBuilder();
            sb.Append("Per-tick cost (avg / peak ms). A tick has 16.7 ms in total.\n");
            double sum = 0.0;
            for (int i = 0; i < (int)Section.count; i++)
            {
                if (i <= (int)Section.hud)
                    sum += Average[i];
                sb.Append(Names[i]).Append(": ")
                  .Append(Average[i].ToString("0.00", CultureInfo.InvariantCulture)).Append(" / ")
                  .Append(Peak[i].ToString("0.00", CultureInfo.InvariantCulture)).Append('\n');
            }
            sb.Append("Mod total: ").Append(sum.ToString("0.00", CultureInfo.InvariantCulture)).Append(" ms");
            sb.Append("  |  hyperspace drives busy: ").Append(hyperspaceActive).Append(" of ").Append(hyperspaceTotal);
            return sb.ToString();
        }
    }

    public static class HyperspaceControls
    {
        private static bool controlsInitialized = false;

        public static string StatusName(Enum state)
        {
            string name = state.ToString();
            return char.ToUpperInvariant(name[0]) + name.Substring(1);
        }

        public static void RegisterControls()
        {
            if (controlsInitialized || MyAPIGateway.Utilities.IsDedicated)
                return;

            controlsInitialized = true;

            RegisterJumpControls<IMyUpgradeModule>();
            RegisterChargeControls();
            RegisterRemoteControls<IMyRemoteControl>();
        }

        private static void SetManualRatio(IMyTerminalBlock block, float ratio)
        {
            var hs = GetHyperspace(block);
            if (!hs.isValid)
                return;

            hs.jumpDistanceRatio = MathHelper.Clamp(ratio, 0f, 1f);
            hs.mode = HyperspaceSystem.JumpMode.manualDistance;
            hs.SelectedGpsCoords = null;
            hs.selectedGpsName = string.Empty;

            if (!MyAPIGateway.Multiplayer.IsServer)
                (hs.hs != null ? hs.hs.hostDrive : hs.cap.hostDrive)?.SendRangeToServer();
        }

        private static void RegisterRemoteControls<T>()
        {
            Func<IMyTerminalBlock, bool> hyper = IsHyperspaceGrid;

            var separator = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSeparator, T>("HyperspaceSeparator_RC");
            separator.Enabled = hyper;
            separator.Visible = hyper;
            MyAPIGateway.TerminalControls.AddControl<T>(separator);

            var fleetJoinBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, T>("HyperspaceFleetJoinBtn_RC");
            fleetJoinBtn.Title = MyStringId.GetOrCompute("Fleet Jump (Join)");
            fleetJoinBtn.Tooltip = MyStringId.GetOrCompute("Joins a nearby friendly fleet jump.");
            fleetJoinBtn.Enabled = hyper;
            fleetJoinBtn.Visible = hyper;
            fleetJoinBtn.SupportsMultipleBlocks = false;
            fleetJoinBtn.Action = OnFleetJoinButtonPressed;
            MyAPIGateway.TerminalControls.AddControl<T>(fleetJoinBtn);

            var fleetJoinAction = MyAPIGateway.TerminalControls.CreateAction<T>("HyperspaceFleetJoinAction_RC");
            fleetJoinAction.Name = new StringBuilder("Join Fleet Jump");
            fleetJoinAction.Icon = "Textures\\GUI\\Icons\\Actions\\Toggle.dds";
            fleetJoinAction.Enabled = hyper;
            fleetJoinAction.Action = OnFleetJoinButtonPressed;
            fleetJoinAction.Writer = ActionFleetJoinWriter;
            MyAPIGateway.TerminalControls.AddAction<T>(fleetJoinAction);

            var statusProp = MyAPIGateway.TerminalControls.CreateProperty<string, T>("HyperspaceStatus");
            statusProp.Enabled = hyper;
            statusProp.Visible = hyper;
            statusProp.Getter = (b) => { var hs = GetHyperspace(b); return hs.isValid ? hs.stateString : "Idle"; };
            MyAPIGateway.TerminalControls.AddControl<T>(statusProp);
        }

        private static void RegisterJumpControls<T>()
        {
            Func<IMyTerminalBlock, bool> hyper = IsHyperspaceDrive;
            var separator = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSeparator, T>("HyperspaceSeparator");
            separator.Enabled = IsStandardHyperspaceDrive;
            separator.Visible = IsStandardHyperspaceDrive;
            MyAPIGateway.TerminalControls.AddControl<T>(separator);

            var jumpBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, T>("HyperspaceJumpBtn");
            jumpBtn.Title = MyStringId.GetOrCompute("Hyperspace Jump / Abort");
            jumpBtn.Tooltip = MyStringId.GetOrCompute("Initiates Hyperspace jump sequence or aborts if charging.");
            jumpBtn.Enabled = hyper;
            jumpBtn.Visible = hyper;
            jumpBtn.SupportsMultipleBlocks = false;
            jumpBtn.Action = OnJumpButtonPressed;
            MyAPIGateway.TerminalControls.AddControl<T>(jumpBtn);

            var jumpAction = MyAPIGateway.TerminalControls.CreateAction<T>("HyperspaceJumpAction");
            jumpAction.Name = new StringBuilder("Hyperspace Jump / Abort");
            jumpAction.Icon = "Textures\\GUI\\Icons\\Actions\\Toggle.dds";
            jumpAction.Enabled = hyper;
            jumpAction.Action = OnJumpButtonPressed;
            jumpAction.Writer = ActionJumpWriter;
            MyAPIGateway.TerminalControls.AddAction<T>(jumpAction);

            var targetAction = MyAPIGateway.TerminalControls.CreateAction<T>("HyperspaceSelectTarget");
            targetAction.Name = new StringBuilder("Jump Target (Blind / GPS)");
            targetAction.Icon = "Textures\\GUI\\Icons\\Actions\\Toggle.dds";
            targetAction.Enabled = IsWarpDrive;
            targetAction.Action = OnTargetMenuPressed;
            targetAction.Writer = ActionTargetWriter;
            MyAPIGateway.TerminalControls.AddAction<T>(targetAction);

            var fleetJumpBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, T>("HyperspaceFleetJumpBtn");
            fleetJumpBtn.Title = MyStringId.GetOrCompute("Fleet Jump (Create / Quit)");
            fleetJumpBtn.Tooltip = MyStringId.GetOrCompute("Creates a fleet jump lobby or manages/leaves formation.");
            fleetJumpBtn.Enabled = hyper;
            fleetJumpBtn.Visible = hyper;
            fleetJumpBtn.SupportsMultipleBlocks = false;
            fleetJumpBtn.Action = OnFleetJumpButtonPressed;
            MyAPIGateway.TerminalControls.AddControl<T>(fleetJumpBtn);

            var fleetJumpAction = MyAPIGateway.TerminalControls.CreateAction<T>("HyperspaceFleetJumpAction");
            fleetJumpAction.Name = new StringBuilder("Start Fleet Jump");
            fleetJumpAction.Icon = "Textures\\GUI\\Icons\\Actions\\Toggle.dds";
            fleetJumpAction.Enabled = hyper;
            fleetJumpAction.Action = OnFleetJumpButtonPressed;
            fleetJumpAction.Writer = ActionFleetWriter;
            MyAPIGateway.TerminalControls.AddAction<T>(fleetJumpAction);

                var fleetJoinBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, T>("HyperspaceFleetJoinBtn");
                fleetJoinBtn.Title = MyStringId.GetOrCompute("Fleet Jump (Join)");
                fleetJoinBtn.Tooltip = MyStringId.GetOrCompute("Joins a nearby friendly fleet jump.");
                fleetJoinBtn.Enabled = hyper;
                fleetJoinBtn.Visible = hyper;
                fleetJoinBtn.SupportsMultipleBlocks = false;
                fleetJoinBtn.Action = OnFleetJoinButtonPressed;
                MyAPIGateway.TerminalControls.AddControl<T>(fleetJoinBtn);

                var fleetJoinAction = MyAPIGateway.TerminalControls.CreateAction<T>("HyperspaceFleetJoinAction");
                fleetJoinAction.Name = new StringBuilder("Join Fleet Jump");
                fleetJoinAction.Icon = "Textures\\GUI\\Icons\\Actions\\Toggle.dds";
                fleetJoinAction.Enabled = hyper;
                fleetJoinAction.Action = OnFleetJoinButtonPressed;
                fleetJoinAction.Writer = ActionFleetJoinWriter;
                MyAPIGateway.TerminalControls.AddAction<T>(fleetJoinAction);

            var distanceSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, T>("HyperspaceDistanceSlider");
            distanceSlider.Title = MyStringId.GetOrCompute("Range");
            distanceSlider.Tooltip = MyStringId.GetOrCompute("Adjusts manual forward jump distance up to the drive's maximum range.");
            distanceSlider.Enabled = hyper;
            distanceSlider.Visible = hyper;
            distanceSlider.SetLimits(0.0f, 1.0f);
            distanceSlider.Getter = (b) => { var hs = GetHyperspace(b); return hs.isValid ? hs.jumpDistanceRatio : 1.0f; };
            distanceSlider.Setter = SetManualRatio;
            distanceSlider.Writer = (b, sb) =>
            {
                var hs = GetHyperspace(b);
                if (!hs.isValid)
                    return;
                double currentKm = hs.GetCurrentManualDistance() / 1000.0;
                double maxKm = (hs.hs?.hostDrive ?? hs.cap?.hostDrive).MaxJumpRange() / 1000.0;
                sb.Append($"{currentKm:N0}km / {maxKm:N0}km");
            };
            MyAPIGateway.TerminalControls.AddControl<T>(distanceSlider);

            var incDistAction = MyAPIGateway.TerminalControls.CreateAction<T>("HyperspaceIncDist");
            incDistAction.Name = new StringBuilder("Increase Jump Distance");
            incDistAction.Icon = "Textures\\GUI\\Icons\\Actions\\Increase.dds";
            incDistAction.Enabled = hyper;
            incDistAction.Action = (b) => { var hs = GetHyperspace(b); if (hs.isValid) SetManualRatio(b, hs.jumpDistanceRatio + 0.05f); };
            incDistAction.Writer = ActionDistWriter;
            MyAPIGateway.TerminalControls.AddAction<T>(incDistAction);

            var decDistAction = MyAPIGateway.TerminalControls.CreateAction<T>("HyperspaceDecDist");
            decDistAction.Name = new StringBuilder("Decrease Jump Distance");
            decDistAction.Icon = "Textures\\GUI\\Icons\\Actions\\Decrease.dds";
            decDistAction.Enabled = hyper;
            decDistAction.Action = (b) => { var hs = GetHyperspace(b); if (hs.isValid) SetManualRatio(b, hs.jumpDistanceRatio - 0.05f); };
            decDistAction.Writer = ActionDistWriter;
            MyAPIGateway.TerminalControls.AddAction<T>(decDistAction);

            var clearGpsBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, T>("HyperspaceClearGps");
            clearGpsBtn.Title = MyStringId.GetOrCompute("Reset to Manual Distance");
            clearGpsBtn.Tooltip = MyStringId.GetOrCompute("Deselects GPS waypoint and returns to manual distance mode.");
            clearGpsBtn.Enabled = hyper;
            clearGpsBtn.Visible = hyper;
            clearGpsBtn.SupportsMultipleBlocks = false;
            clearGpsBtn.Action = (b) =>
            {
                var hs = GetHyperspace(b);
                if (!hs.isValid) return;
                hs.SelectedGpsCoords = null;
                hs.selectedGpsName = string.Empty;
                hs.mode = HyperspaceSystem.JumpMode.manualDistance;
                b.UpdateVisual();
            };
            MyAPIGateway.TerminalControls.AddControl<T>(clearGpsBtn);

            var gpsListbox = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlListbox, T>("HyperspaceGpsList");
            gpsListbox.Title = MyStringId.GetOrCompute("Select GPS Destination");
            gpsListbox.Tooltip = MyStringId.GetOrCompute("Select a GPS coordinate from your personal waypoints.");
            gpsListbox.VisibleRowsCount = 6;
            gpsListbox.SupportsMultipleBlocks = false;
            gpsListbox.Enabled = hyper;
            gpsListbox.Visible = hyper;
            gpsListbox.ListContent = PopulateGpsList;
            gpsListbox.ItemSelected = OnGpsSelected;
            MyAPIGateway.TerminalControls.AddControl<T>(gpsListbox);

            var gpsProp = MyAPIGateway.TerminalControls.CreateProperty<string, T>("HyperspaceTargetGPS");
            gpsProp.Enabled = hyper;
            gpsProp.Visible = hyper;
            gpsProp.Getter = GetGpsProperty;
            gpsProp.Setter = SetGpsProperty;
            MyAPIGateway.TerminalControls.AddControl<T>(gpsProp);

            var statusProp = MyAPIGateway.TerminalControls.CreateProperty<string, T>("HyperspaceStatus");
            statusProp.Enabled = hyper;
            statusProp.Visible = hyper;
            statusProp.Getter = (b) => { var hs = GetHyperspace(b); return hs.isValid ? hs.stateString : "Idle"; };
            MyAPIGateway.TerminalControls.AddControl<T>(statusProp);

            var distProp = MyAPIGateway.TerminalControls.CreateProperty<float, T>("HyperspaceDistanceRatio");
            distProp.Enabled = hyper;
            distProp.Visible = hyper;
            distProp.Getter = (b) => { var hs = GetHyperspace(b); return hs.isValid ? hs.jumpDistanceRatio : 1.0f; };
            distProp.Setter = (b, v) =>
            {
                var hs = GetHyperspace(b);
                if (hs.isValid) hs.jumpDistanceRatio = MathHelper.Clamp(v, 0f, 1f);
            };
            MyAPIGateway.TerminalControls.AddControl<T>(distProp);
        }

        private static WarpDrive ChargeDrive(IMyTerminalBlock block)
        {
            var drive = block?.GameLogic?.GetAs<WarpDrive>();
            return drive != null && drive.usesEnergyStore ? drive : null;
        }

        private static void SetCharging(IMyTerminalBlock block, bool enabled)
        {
            var drive = ChargeDrive(block);
            if (drive != null)
                drive.SetChargeSettings(drive.chargeMode, enabled);
        }

        private static void StepChargeMode(IMyTerminalBlock block, int step)
        {
            var drive = ChargeDrive(block);
            if (drive != null)
                drive.SetChargeSettings((drive.chargeMode + step + WarpDrive.ChargeMinutes.Length) % WarpDrive.ChargeMinutes.Length, drive.chargingEnabled);
        }

        private static void ChargeModeWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var drive = ChargeDrive(block);
            if (drive != null)
                sb.Append(WarpDrive.ChargeModeNames[drive.chargeMode]);
        }

        private static void ChargingWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var drive = ChargeDrive(block);
            if (drive != null)
                sb.Append(drive.chargingEnabled ? "On" : "Off");
        }

        private static void RegisterChargeControls()
        {
            var chargeSwitch = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlOnOffSwitch, IMyUpgradeModule>("HyperspaceCharging");
            chargeSwitch.Title = MyStringId.GetOrCompute("Hyperspace Charging");
            chargeSwitch.Tooltip = MyStringId.GetOrCompute("Turns charging of the hyperspace store on or off. Stored energy is kept while off.");
            chargeSwitch.OnText = MyStringId.GetOrCompute("On");
            chargeSwitch.OffText = MyStringId.GetOrCompute("Off");
            chargeSwitch.Enabled = IsHyperspaceDrive;
            chargeSwitch.Visible = IsHyperspaceDrive;
            chargeSwitch.Getter = (b) => { var d = ChargeDrive(b); return d == null || d.chargingEnabled; };
            chargeSwitch.Setter = SetCharging;
            MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(chargeSwitch);

            var modeBox = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlCombobox, IMyUpgradeModule>("HyperspaceChargeMode");
            modeBox.Title = MyStringId.GetOrCompute("Charge Mode");
            modeBox.Tooltip = MyStringId.GetOrCompute("How fast the hyperspace store fills from empty: Low 20 min, Medium 10 min, High 5 min. Faster modes draw more power while charging.");
            modeBox.Enabled = IsHyperspaceDrive;
            modeBox.Visible = IsHyperspaceDrive;
            modeBox.ComboBoxContent = (list) =>
            {
                for (int i = 0; i < WarpDrive.ChargeMinutes.Length; i++)
                    list.Add(new MyTerminalControlComboBoxItem { Key = i, Value = MyStringId.GetOrCompute(WarpDrive.ChargeModeNames[i] + " (" + WarpDrive.ChargeMinutes[i].ToString("0") + " min)") });
            };
            modeBox.Getter = (b) => { var d = ChargeDrive(b); return d != null ? d.chargeMode : WarpDrive.defaultChargeMode; };
            modeBox.Setter = (b, v) => { var d = ChargeDrive(b); if (d != null) d.SetChargeSettings((int)v, d.chargingEnabled); };
            MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(modeBox);

            var toggleAction = MyAPIGateway.TerminalControls.CreateAction<IMyUpgradeModule>("HyperspaceChargingToggle");
            toggleAction.Name = new StringBuilder("Hyperspace Charging On/Off");
            toggleAction.Icon = "Textures\\GUI\\Icons\\Actions\\Toggle.dds";
            toggleAction.Enabled = IsHyperspaceDrive;
            toggleAction.Action = (b) => { var d = ChargeDrive(b); if (d != null) SetCharging(b, !d.chargingEnabled); };
            toggleAction.Writer = ChargingWriter;
            MyAPIGateway.TerminalControls.AddAction<IMyUpgradeModule>(toggleAction);

            var onAction = MyAPIGateway.TerminalControls.CreateAction<IMyUpgradeModule>("HyperspaceChargingOn");
            onAction.Name = new StringBuilder("Hyperspace Charging On");
            onAction.Icon = "Textures\\GUI\\Icons\\Actions\\SwitchOn.dds";
            onAction.Enabled = IsHyperspaceDrive;
            onAction.Action = (b) => SetCharging(b, true);
            onAction.Writer = ChargingWriter;
            MyAPIGateway.TerminalControls.AddAction<IMyUpgradeModule>(onAction);

            var offAction = MyAPIGateway.TerminalControls.CreateAction<IMyUpgradeModule>("HyperspaceChargingOff");
            offAction.Name = new StringBuilder("Hyperspace Charging Off");
            offAction.Icon = "Textures\\GUI\\Icons\\Actions\\SwitchOff.dds";
            offAction.Enabled = IsHyperspaceDrive;
            offAction.Action = (b) => SetCharging(b, false);
            offAction.Writer = ChargingWriter;
            MyAPIGateway.TerminalControls.AddAction<IMyUpgradeModule>(offAction);

            var nextAction = MyAPIGateway.TerminalControls.CreateAction<IMyUpgradeModule>("HyperspaceChargeModeNext");
            nextAction.Name = new StringBuilder("Next Charge Mode");
            nextAction.Icon = "Textures\\GUI\\Icons\\Actions\\Increase.dds";
            nextAction.Enabled = IsHyperspaceDrive;
            nextAction.Action = (b) => StepChargeMode(b, 1);
            nextAction.Writer = ChargeModeWriter;
            MyAPIGateway.TerminalControls.AddAction<IMyUpgradeModule>(nextAction);

            var prevAction = MyAPIGateway.TerminalControls.CreateAction<IMyUpgradeModule>("HyperspaceChargeModePrev");
            prevAction.Name = new StringBuilder("Previous Charge Mode");
            prevAction.Icon = "Textures\\GUI\\Icons\\Actions\\Decrease.dds";
            prevAction.Enabled = IsHyperspaceDrive;
            prevAction.Action = (b) => StepChargeMode(b, -1);
            prevAction.Writer = ChargeModeWriter;
            MyAPIGateway.TerminalControls.AddAction<IMyUpgradeModule>(prevAction);
        }

        private static void ActionJumpWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var hs = GetHyperspace(block);
            if (!hs.isValid)
            {
                sb.Append("No FSD");
                return;
            }

            var grid = block.CubeGrid;
            if (grid != null && FleetJumpSystem.IsGridInFleet(grid.EntityId))
            {
                if (FleetJumpSystem.IsJumpLeader(grid.EntityId))
                    sb.Append("Leader");
                else
                    sb.Append("In Fleet");
                return;
            }

            if (hs.isIdle) { sb.Append("Hyper"); }
            else if (hs.isCharging) { sb.Append("Abort"); }
            else if (hs.isActive) { sb.Append("Active"); }
        }

        private static void ActionFleetWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var hs = GetHyperspace(block);
            if (!hs.isValid)
            {
                sb.Append("No FSD");
                return;
            }

            var grid = block.CubeGrid;
            if (grid == null)
            {
                sb.Append("Fleet");
                return;
            }

            if (FleetJumpSystem.IsGridInFleet(grid.EntityId))
            {
                if (FleetJumpSystem.IsJumpLeader(grid.EntityId))
                    sb.Append("Leader");
                else
                    sb.Append("Quit");
                return;
            }

            sb.Append("Create");
        }

        private static void ActionFleetJoinWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var hs = GetHyperspace(block);
            if (!hs.isValid)
            {
                sb.Append("No FSD");
                return;
            }

            var grid = block.CubeGrid;
            if (grid == null)
            {
                sb.Append("Join");
                return;
            }

            if (FleetJumpSystem.IsGridInFleet(grid.EntityId))
            {
                if (FleetJumpSystem.IsJumpLeader(grid.EntityId))
                    sb.Append("Leader");
                else
                    sb.Append("In Fleet");
                return;
            }

            var player = MyAPIGateway.Session?.Player;
            long playerId = player?.IdentityId ?? 0L;
            if (FleetJumpSystem.GetNearestFriendlyLobby(grid, playerId) != null)
            {
                sb.Append("Join");
            }
            else
            {
                sb.Append("Join");
            }
        }

        private static void ActionDistWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var hs = GetHyperspace(block);
            if (hs.isValid)
                sb.Append($"{hs.GetCurrentManualDistance() / 1000.0:N0}km");
        }

        public static WarpDrive GetWarpDrive(IMyTerminalBlock block)
        {
            if (block == null) return null;

            var directDrive = block.GameLogic?.GetAs<WarpDrive>();
            if (directDrive != null)
                return directDrive;

            var grid = block.CubeGrid as MyCubeGrid;
            if (grid == null) return null;

            if (WarpDriveSession.instance != null)
            {
                var system = WarpDriveSession.instance.GetGridWarpSystem(grid);
                if (system?.hyperspace?.hostDrive != null)
                    return system.hyperspace.hostDrive;
                if (system?.capitalFSD?.hostDrive != null)
                    return system.capitalFSD.hostDrive;
            }

            foreach (var fat in grid.GetFatBlocks())
            {
                var drive = fat?.GameLogic?.GetAs<WarpDrive>();
                if (drive != null && drive.block != null && drive.block.IsFunctional)
                    return drive;
            }

            if (block.CubeGrid != null)
            {
                var group = new List<IMyCubeGrid>();
                MyAPIGateway.GridGroups.GetGroup(block.CubeGrid, GridLinkTypeEnum.Physical, group);
                foreach (var g in group)
                {
                    var mg = g as MyCubeGrid;
                    if (mg == null || mg == grid) continue;
                    foreach (var fat in mg.GetFatBlocks())
                    {
                        var drive = fat?.GameLogic?.GetAs<WarpDrive>();
                        if (drive != null && drive.block != null && drive.block.IsFunctional)
                            return drive;
                    }
                }
            }

            return null;
        }

        public struct HyperspaceAdapter
        {
            public readonly HyperspaceSystem hs;
            public readonly CapitalFSD cap;

            public HyperspaceAdapter(WarpDrive d)
            {
                hs = d == null || (d.isCapitalFSD && d.capitalFSD != null) ? null : d.hyperspace;
                cap = d == null || hs != null ? null : d.capitalFSD;
            }

            public bool isValid => (hs != null) || (cap != null);

            public float jumpDistanceRatio
            {
                get { return (hs != null) ? hs.jumpDistanceRatio : (cap != null ? cap.jumpDistanceRatio : 1f); }
                set { if (hs != null) hs.jumpDistanceRatio = value; else if (cap != null) cap.jumpDistanceRatio = value; }
            }

            public HyperspaceSystem.JumpMode mode
            {
                get { return (hs != null) ? hs.mode : (cap != null ? cap.mode : HyperspaceSystem.JumpMode.manualDistance); }
                set { if (hs != null) hs.mode = value; else if (cap != null) cap.mode = value; }
            }

            public string selectedGpsName
            {
                get { return (hs != null) ? hs.selectedGpsName : (cap != null ? cap.selectedGpsName : string.Empty); }
                set { if (hs != null) hs.selectedGpsName = value; else if (cap != null) cap.selectedGpsName = value; }
            }

            public Vector3D? SelectedGpsCoords
            {
                get { return (hs != null) ? hs.SelectedGpsCoords : (cap != null ? cap.SelectedGpsCoords : null); }
                set { if (hs != null) hs.SelectedGpsCoords = value; else if (cap != null) cap.SelectedGpsCoords = value; }
            }

            public string stateString => (hs != null) ? StatusName(hs.state) : (cap != null ? StatusName(cap.state) : "Idle");

            public bool isIdle => (hs != null) ? hs.state == HyperspaceSystem.HyperState.idle : (cap != null ? cap.state == CapitalFSD.CapState.idle : true);
            public bool isActive => (hs != null) ? hs.state == HyperspaceSystem.HyperState.active : (cap != null ? cap.state == CapitalFSD.CapState.transit : false);
            public bool isCharging => (hs != null) ? (hs.state == HyperspaceSystem.HyperState.charging || hs.state == HyperspaceSystem.HyperState.holdingCharge || hs.state == HyperspaceSystem.HyperState.countdown) : (cap != null ? (cap.state == CapitalFSD.CapState.charging || cap.state == CapitalFSD.CapState.holdingCharge || cap.state == CapitalFSD.CapState.engageRiser) : false);

            public double GetCurrentManualDistance() => (hs != null) ? hs.GetCurrentManualDistance() : (cap != null ? cap.GetCurrentManualDistance() : 0);

            public double GetMaxJumpDistance() => (hs != null) ? hs.GetMaxJumpDistance() : (cap != null ? cap.GetMaxJumpDistance() : 0);

        }

        private static bool IsWarpDrive(IMyTerminalBlock block)
        {
            return block?.GameLogic?.GetAs<WarpDrive>() != null;
        }

        private static bool IsHyperspaceDrive(IMyTerminalBlock block)
        {
            var drive = block?.GameLogic?.GetAs<WarpDrive>();
            return drive != null && (drive.supportsHyperspace || drive.isCapitalFSD);
        }

        private static bool IsHyperspaceGrid(IMyTerminalBlock block)
        {
            var drive = GetWarpDrive(block);
            return drive != null && (drive.supportsHyperspace || drive.isCapitalFSD);
        }

        private static bool IsStandardHyperspaceDrive(IMyTerminalBlock block)
        {
            var drive = block?.GameLogic?.GetAs<WarpDrive>();
            return drive != null && drive.supportsHyperspace;
        }

        private static HyperspaceAdapter GetHyperspace(IMyTerminalBlock block)
        {
            return new HyperspaceAdapter(GetWarpDrive(block));
        }

        private static string GetGpsProperty(IMyTerminalBlock block)
        {
            var hs = GetHyperspace(block);
            if (!hs.isValid || !hs.SelectedGpsCoords.HasValue) return string.Empty;
            var c = hs.SelectedGpsCoords.Value;
            return $"GPS:{hs.selectedGpsName}:{c.X:F2}:{c.Y:F2}:{c.Z:F2}:";
        }

        private static void SetGpsProperty(IMyTerminalBlock block, string gpsString)
        {
            var hs = GetHyperspace(block);
            if (!hs.isValid) return;

            if (string.IsNullOrWhiteSpace(gpsString))
            {
                hs.SelectedGpsCoords = null;
                hs.selectedGpsName = string.Empty;
                hs.mode = HyperspaceSystem.JumpMode.manualDistance;
                block.UpdateVisual();
                return;
            }

            string name;
            Vector3D coords;
            if (TryParseGps(gpsString, out name, out coords))
            {
                hs.SelectedGpsCoords = coords;
                hs.selectedGpsName = name;
                hs.mode = HyperspaceSystem.JumpMode.gpsWaypoint;
                block.UpdateVisual();
            }
        }

        public static bool TryParseGps(string input, out string name, out Vector3D coords)
        {
            name = "GPS";
            coords = Vector3D.Zero;
            if (string.IsNullOrWhiteSpace(input))
                return false;

            input = input.Trim();

            if (input.StartsWith("GPS:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = input.Split(':');
                if (parts.Length >= 5)
                {
                    name = parts[1];
                    double x, y, z;
                    if (double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                        double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                        double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                    {
                        coords = new Vector3D(x, y, z);
                        return true;
                    }
                }
            }

            char[] seps = new char[] { ':', ',', ';', ' ' };
            var segments = input.Split(seps, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 3)
            {
                double x, y, z;
                if (double.TryParse(segments[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                    double.TryParse(segments[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                    double.TryParse(segments[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                {
                    name = "Target";
                    coords = new Vector3D(x, y, z);
                    return true;
                }
            }

            var player = MyAPIGateway.Session?.Player;
            if (player != null)
            {
                var gpsList = MyAPIGateway.Session.GPS.GetGpsList(player.IdentityId);
                if (gpsList != null)
                {
                    foreach (var g in gpsList)
                    {
                        if (string.Equals(g.Name, input, StringComparison.OrdinalIgnoreCase))
                        {
                            name = g.Name;
                            coords = g.Coords;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static void PopulateGpsList(IMyTerminalBlock block, List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selected)
        {
            var hs = GetHyperspace(block);
            if (!hs.isValid) return;

            var player = MyAPIGateway.Session?.Player;
            if (player == null) return;

            var gpsList = MyAPIGateway.Session.GPS.GetGpsList(player.IdentityId);
            if (gpsList == null) return;

            foreach (var gps in gpsList)
            {
                var item = new MyTerminalControlListBoxItem(
                    MyStringId.GetOrCompute(gps.Name),
                    MyStringId.GetOrCompute($"{gps.Coords.X:F0}, {gps.Coords.Y:F0}, {gps.Coords.Z:F0}"),
                    gps
                );
                items.Add(item);

                if (hs.mode == HyperspaceSystem.JumpMode.gpsWaypoint && hs.selectedGpsName == gps.Name)
                {
                    selected.Add(item);
                }
            }
        }

        private static void OnGpsSelected(IMyTerminalBlock block, List<MyTerminalControlListBoxItem> selected)
        {
            var hs = GetHyperspace(block);
            if (!hs.isValid) return;

            if (selected != null && selected.Count > 0)
            {
                var gps = selected[0].UserData as IMyGps;
                if (gps != null)
                {
                    hs.SelectedGpsCoords = gps.Coords;
                    hs.selectedGpsName = gps.Name;
                    hs.mode = HyperspaceSystem.JumpMode.gpsWaypoint;
                    block.UpdateVisual();
                }
            }
        }

        internal static void OnJumpButtonPressed(IMyTerminalBlock block)
        {
            var drive = GetWarpDrive(block);
            if (drive == null || (!drive.supportsHyperspace && !drive.isCapitalFSD))
                return;

            var player = MyAPIGateway.Session?.Player;
            long playerId = player?.IdentityId ?? 0L;
            var hs = new HyperspaceAdapter(drive);

            var msg = new HyperspaceMessage
            {
                entityId = drive.block.EntityId,
                mode = hs.isValid ? (int)hs.mode : 0,
                jumpDistanceRatio = hs.isValid ? hs.jumpDistanceRatio : 1.0f,
                hasGpsCoords = hs.isValid && hs.SelectedGpsCoords.HasValue,
                GpsCoords = (hs.isValid && hs.SelectedGpsCoords.HasValue) ? hs.SelectedGpsCoords.Value : Vector3D.Zero,
                gpsName = hs.isValid ? hs.selectedGpsName : string.Empty
            };

            byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);

            if (MyAPIGateway.Multiplayer.IsServer)
            {
                hs.hs?.TriggerJump(playerId);
                hs.cap?.TriggerJump(playerId);
            }
            else
            {
                MyAPIGateway.Multiplayer.SendMessageToServer(WarpDriveSession.hyperspaceTogglePacket, data);
            }
        }

        private static void OnFleetJumpButtonPressed(IMyTerminalBlock block)
        {
            var player = MyAPIGateway.Session?.Player;
            long playerId = player?.IdentityId ?? 0L;
            FleetJumpSystem.InitiateFleetJump(block, playerId);
        }

        private static void OnTargetMenuPressed(IMyTerminalBlock block)
        {
            FsdHud.ToggleTargetMenu(GetWarpDrive(block));
        }

        private static void ActionTargetWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            if (FsdHud.IsTargetMenuOpen)
            {
                sb.Append("Lock");
                return;
            }

            var hs = GetHyperspace(block);
            if (!hs.isValid)
            {
                var drive = GetWarpDrive(block);
                Vector3D lockCoords;
                string lockName;
                if (drive != null && CruiseLock.TryGet(drive.warpSystem, out lockCoords, out lockName) && !string.IsNullOrEmpty(lockName))
                    sb.Append(lockName.Length > 7 ? lockName.Substring(0, 7) : lockName);
                else
                    sb.Append("GPS");
                return;
            }

            string name = hs.mode == HyperspaceSystem.JumpMode.gpsWaypoint && hs.SelectedGpsCoords.HasValue ? hs.selectedGpsName : "Blind";
            sb.Append(string.IsNullOrEmpty(name) ? "GPS" : (name.Length > 7 ? name.Substring(0, 7) : name));
        }

        private static void OnFleetJoinButtonPressed(IMyTerminalBlock block)
        {
            var player = MyAPIGateway.Session?.Player;
            long playerId = player?.IdentityId ?? 0L;
            FleetJumpSystem.InitiateFleetJoin(block, playerId);
        }
    }
}
