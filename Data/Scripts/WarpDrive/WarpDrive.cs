using Sandbox.Common.ObjectBuilders;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.EntityComponents;
using Sandbox.ModAPI;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.Game.Models;
using VRage.ModAPI;
using VRage.ObjectBuilders;
using VRage.Utils;
using VRage.Voxels;
using VRageMath;

namespace WarpDriveMod
{
    [MyEntityComponentDescriptor(typeof(MyObjectBuilder_UpgradeModule), false,
        "FSDriveLarge", "FSDriveLarge_A",
        "FSDriveSmall", "FSDriveSmall_A",
        "FSDriveLargeReskin", "FSDriveLargeReskin_A",
        "PrototechFSDriveLarge", "PrototechFSDriveLarge_S", "PrototechFSDriveCapital",
        "PrototechFSDriveSmall", "PrototechFSDriveSmall_S")]
    public class WarpDrive : MyGameLogicComponent
    {
        public static readonly Guid CapStorageGuid = new Guid("B6E1C3A2-5D47-4F0A-9C8E-2A7D1F3B6E50");
        private static readonly Dictionary<long, WarpDrive> DrivesById = new Dictionary<long, WarpDrive>();

        public static void Unload()
        {
            DrivesById.Clear();
            debugDraw.Clear();
        }

        public static WarpDrive Find(long entityId)
        {
            WarpDrive drive;
            return DrivesById.TryGetValue(entityId, out drive) ? drive : null;
        }

        public float capStoredMWh { get; private set; }

        private bool capLoaded;
        private float capLastSaved = -1f;
        private float capLastSynced = -1f;
        private int capSyncTicks;
        private float capDrawMW;

        public static readonly float[] ChargeMinutes = { 20f, 10f, 5f };
        public static readonly string[] ChargeModeNames = { "Low", "Medium", "High" };
        public const int defaultChargeMode = 1;
        public int chargeMode { get; private set; } = defaultChargeMode;
        public bool chargingEnabled { get; private set; } = true;
        private bool chargeSettingsDirty;
        public float rangeRatio = 1f;
        private float heatSaved;
        private float rangeLastSynced = 1f;
        private int rangeSentFrame = -1000;

        private readonly List<long> BlackoutIds = new List<long>();
        private int blackoutTicks;
        private bool blackoutSaved;

        private readonly List<string> WipeSnapshot = new List<string>();
        private long capEntityId;

        public IMyFunctionalBlock block { get; private set; }
        public WarpSystem warpSystem { get; private set; }
        public HyperspaceSystem hyperspace => warpSystem?.hyperspace;
        public CapitalFSD capitalFSD => warpSystem?.capitalFSD;
        public bool supportsHyperspace
        {
            get
            {
                return block?.BlockDefinition != null && new[] { "FSDriveLarge_A", "FSDriveSmall_A", "FSDriveLargeReskin_A", "PrototechFSDriveLarge", "PrototechFSDriveLarge_S", "PrototechFSDriveSmall", "PrototechFSDriveSmall_S" }.Contains(block.BlockDefinition.SubtypeId);
            }
        }
        public bool isCapitalFSD
        {
            get
            {
                if (block?.BlockDefinition == null) return false;
                return block.BlockDefinition.SubtypeId == "PrototechFSDriveCapital";
            }
        }
        public bool supportsSupercruise => !isCapitalFSD;
        public bool usesEnergyStore => supportsHyperspace || isCapitalFSD;

        private double mwhPerKm;
        private int mwhPerKmTick;

        public double MWhPerKm(bool refresh = false)
        {
            int now = MyAPIGateway.Session?.GameplayFrameCounter ?? 0;
            if (refresh || mwhPerKm <= 0.0 || now - mwhPerKmTick >= 600 || now < mwhPerKmTick)
            {
                mwhPerKmTick = now;
                mwhPerKm = WarpSystem.GetDrivePower(this, warpSystem?.GetShipMass() ?? 0f, 1f, true) / 3600.0;
            }
            return mwhPerKm;
        }

        public double JumpEnergyMWh(double meters)
        {
            return MWhPerKm() * Math.Max(meters, 0.0) / 1000.0;
        }

        public double AffordableDistance()
        {
            double perKm = MWhPerKm();
            return perKm > 0.0 ? capStoredMWh / perKm * 1000.0 : 0.0;
        }

        public double MaxJumpRange()
        {
            return isCapitalFSD ? CapitalFSD.hardMaxCapitalJumpDistance : HyperspaceSystem.hardMaxJumpDistance;
        }

        public double ChargedRange()
        {
            return StoreFull() ? MaxJumpRange() : Math.Min(AffordableDistance(), MaxJumpRange());
        }

        public bool HasEnergyForJump(double meters)
        {
            return capStoredMWh + 0.0001 >= JumpEnergyMWh(meters) || (StoreFull() && meters <= MaxJumpRange());
        }

        private bool StoreFull()
        {
            float capacity = (float)StoreCapacityMWh();
            return usesEnergyStore && capacity > 0f && capStoredMWh >= capacity * 0.99999f;
        }

        public double StoreCapacityMWh()
        {
            return usesEnergyStore ? JumpEnergyMWh(MaxJumpRange()) : 0.0;
        }

        private bool StoreSystemIdle()
        {
            if (isCapitalFSD)
                return capitalFSD != null && capitalFSD.state == CapitalFSD.CapState.idle;
            return hyperspace != null && hyperspace.state == HyperspaceSystem.HyperState.idle
                && warpSystem != null && warpSystem.warpState == WarpSystem.State.idle;
        }
        public bool isPrototech
        {
            get
            {
                return block?.BlockDefinition != null && new[] { "PrototechFSDriveLarge", "PrototechFSDriveLarge_S", "PrototechFSDriveCapital", "PrototechFSDriveSmall", "PrototechFSDriveSmall_S" }.Contains(block.BlockDefinition.SubtypeId);
            }
        }
        public bool hasPower => sink.CurrentInputByType(MyResourceDistributorComponent.ElectricityId) >= Math.Min(prevRequiredPower, _requiredPower);

        public const float jumpDrawMW = 1f;
        private bool jumpDrawOn;
        private int jumpDrawStart;

        private static readonly string[] emissiveNames = { "Emissive", "Emissive0", "Emissive1", "Emissive2", "Emissive3" };
        private Color emissiveColor;
        private bool emissiveFunctional;
        public bool hasJumpPower => !jumpDrawOn || (MyAPIGateway.Session?.GameplayFrameCounter ?? 0) - jumpDrawStart < 10
            || sink.CurrentInputByType(MyResourceDistributorComponent.ElectricityId) >= jumpDrawMW - 0.001f;
        public float heat;
        public bool isRestabilizing => countdownTick > 0;
        
        // Ugly workaround
        public float requiredPower
        {
            get
            {
                return _requiredPower;
            }
            set
            {
                prevRequiredPower = _requiredPower;
                _requiredPower = value;
            }
        }
        private float prevRequiredPower;
        private float _requiredPower;
        private MyResourceSinkComponent sink;
        private long initStart;
        private bool started = false;
        private bool sinkUpdated = false;
        private int countdownTick;
        public static readonly List<LineD> debugDraw = new List<LineD>();
        private static readonly MyStorageData coarseRock = new MyStorageData(MyStorageDataTypeFlags.Content);
        private static readonly MyStorageData fineRock = new MyStorageData(MyStorageDataTypeFlags.Content);

        public override void Init(MyObjectBuilder_EntityBase objectBuilder)
        {
            base.Init(objectBuilder);

            block = (IMyFunctionalBlock)Entity;
            Settings.GetShared();

            InitPowerSystem();

            if (WarpDriveSession.instance != null)
                initStart = WarpDriveSession.instance.runtime;

            if (!MyAPIGateway.Utilities.IsDedicated)
                block.AppendingCustomInfo += Block_AppendingCustomInfo;

            NeedsUpdate = MyEntityUpdateEnum.EACH_FRAME | MyEntityUpdateEnum.EACH_10TH_FRAME;
        }

        private void Block_AppendingCustomInfo(IMyTerminalBlock arg1, StringBuilder info)
        {
            if (arg1 == null || Settings.instance == null || warpSystem == null || (!supportsSupercruise && !isCapitalFSD))
                return;

            if (supportsSupercruise)
            {
                info?.AppendLine("Current Required Power: " + requiredPower.ToString("N") + " MW");
                info?.AppendLine("Max Supercruise Power: " + WarpSystem.GetCruisePower(this, warpSystem.GetShipMass(), Settings.instance.maxSpeed).ToString("N") + " MW");
            }

            if (usesEnergyStore)
            {
                info?.AppendLine("Capacitor Charge: " + capStoredMWh.ToString("N1") + " / " + StoreCapacityMWh().ToString("N1") + " MWh");
                info?.AppendLine("Max Hyperdrive Range: " + (MaxJumpRange() / 1000.0).ToString("N0") + "km");
                info?.AppendLine("Charged Range: " + (ChargedRange() / 1000.0).ToString("N0") + "km");
            }

            if (!supportsSupercruise && !isCapitalFSD)
                return;

                float capacity, breakEvenPower;
                warpSystem.HeatInfo(this, out capacity, out breakEvenPower);

            if (HeatSink.heatEnabled)
            {
                info?.AppendLine("System Heat: " + Math.Ceiling(heat * 10f).ToString("0") + "/" + (capacity * 10f).ToString("0"));

                if (supportsSupercruise)
                info?.AppendLine("Thermal Buildup Point: " + breakEvenPower.ToString("N") + " MW");
            }
        }

        public override void UpdateBeforeSimulation10()
        {
            if (WarpDriveSession.instance == null || block == null)
                return;

            WarpDriveSession.instance.InitJumpControl();

            UpdateCapacitor();
            UpdateBlackout();
            if (WipeSnapshot.Count > 0 && (capitalFSD == null || capitalFSD.state == CapitalFSD.CapState.idle))
                RestoreAfterWipe();

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                block.RefreshCustomInfo();
                UpdateEmissives();
            }
        }

        private void UpdateEmissives()
        {
            bool spooling = false;
            bool active = false;
            if (warpSystem != null && warpSystem.primaryDrive == this)
            {
                spooling = warpSystem.warpState == WarpSystem.State.charging;
                active = warpSystem.warpState == WarpSystem.State.active;
            }

            if (isCapitalFSD)
            {
                if (capitalFSD != null && capitalFSD.hostDrive == this)
                {
                    CapitalFSD.CapState state = capitalFSD.state;
                    spooling |= state == CapitalFSD.CapState.charging || state == CapitalFSD.CapState.holdingCharge || state == CapitalFSD.CapState.engageRiser;
                    active |= state == CapitalFSD.CapState.jumpIn || state == CapitalFSD.CapState.transit || state == CapitalFSD.CapState.jumpOut;
                }
            }
            else if (hyperspace != null && hyperspace.hostDrive == this)
            {
                HyperspaceSystem.HyperState state = hyperspace.state;
                spooling |= state == HyperspaceSystem.HyperState.charging || state == HyperspaceSystem.HyperState.holdingCharge || state == HyperspaceSystem.HyperState.countdown;
                active |= state == HyperspaceSystem.HyperState.active;
            }

            Color color;
            if (!block.IsWorking)
                color = new Color(255, 0, 0);
            else if (active)
                color = new Color(0, 255, 0);
            else if (spooling)
                color = new Color(255, 255, 0);
            else
                color = new Color(0, 180, 180);

            if (color == emissiveColor && block.IsFunctional == emissiveFunctional)
                return;

            emissiveColor = color;
            emissiveFunctional = block.IsFunctional;
            foreach (string name in emissiveNames)
                ((MyCubeBlock)Entity).SetEmissiveParts(name, color, 1f);
        }

        public override void UpdateBeforeSimulation()
        {
            if (WarpDriveSession.instance == null)
                return;

            if (countdownTick > 0)
                countdownTick--;

            UpdateJumpDraw();

            if (!started)
            {
                if (warpSystem != null && warpSystem.valid)
                    started = true;
                else if (initStart <= WarpDriveSession.instance.runtime - 1)
                {
                    WarpSystem system = WarpDriveSession.instance.GetWarpSystem(this);
                    if (system == null)
                        return;

                    SetWarpSystem(system);
                    started = true;
                }
            }
            else
            {
                bool inUse = warpSystem != null && warpSystem.warpState != WarpSystem.State.idle;
                if (inUse || !sinkUpdated)
                {
                sink.Update();
                    sinkUpdated = !inUse;
                }
            }
        }

        public void IsRestabilizing()
        {
            if (block == null || !MyAPIGateway.Multiplayer.IsServer)
                return;

            countdownTick = 120;
        }

        public override bool IsSerialized()
        {
            if (capLoaded && Math.Abs(heat - heatSaved) > 0.0001f)
            {
                chargeSettingsDirty = true;
                SaveCapacitorStorage();
            }
            return base.IsSerialized();
        }

        public override void Close()
        {
            SaveCapacitorStorage();
            if (capEntityId != 0)
                DrivesById.Remove(capEntityId);

            if (!MyAPIGateway.Utilities.IsDedicated && block != null)
                block.AppendingCustomInfo -= Block_AppendingCustomInfo;

            if (warpSystem != null)
            {
                warpSystem.OnSystemInvalidatedAction -= OnSystemInvalidated;
                warpSystem.hyperspace?.Close();
                warpSystem.capitalFSD?.Close();
            }
        }

        private void InitPowerSystem()
        {
            sink = new MyResourceSinkComponent();
            sink.Init(MyStringHash.GetOrCompute("Charging"),
                0f,
                ComputeRequiredPower, (MyCubeBlock)Entity);

            Entity.Components.Add(sink);
            sink.Update();
        }

        private float ComputeRequiredPower()
        {
            if (warpSystem == null || warpSystem.warpState == WarpSystem.State.idle)
                requiredPower = 0;

            return requiredPower + capDrawMW + (jumpDrawOn ? jumpDrawMW : 0f);
        }

        private void UpdateJumpDraw()
        {
            bool on = isCapitalFSD
                ? capitalFSD != null && capitalFSD.hostDrive == this && capitalFSD.state != CapitalFSD.CapState.idle
                : hyperspace != null && hyperspace.hostDrive == this && hyperspace.state != HyperspaceSystem.HyperState.idle;
            if (on == jumpDrawOn || sink == null)
                return;

            jumpDrawOn = on;
            jumpDrawStart = MyAPIGateway.Session?.GameplayFrameCounter ?? 0;
            sink.SetMaxRequiredInputByType(MyResourceDistributorComponent.ElectricityId, capDrawMW + requiredPower + (on ? jumpDrawMW : 0f));
            sink.Update();
        }

        private static bool isAuthority => NetAuthority.isAuthority;

        private void UpdateCapacitor()
        {
            if (!capLoaded)
                LoadCapacitorStorage();

            if (!usesEnergyStore || (isCapitalFSD ? capitalFSD == null : hyperspace == null))
            {
                SetCapacitorDraw(0f);
                return;
            }

            float capacity = (float)StoreCapacityMWh();
            bool idle = StoreSystemIdle();

            if (capacity > 0f && capStoredMWh > capacity && idle)
                capStoredMWh = capacity;

            bool canCharge = chargingEnabled && block.IsFunctional && block.Enabled && idle && capStoredMWh < capacity - 0.0001f;

            SetCapacitorDraw(canCharge ? capacity / (ChargeMinutes[chargeMode] / 60f) : 0f);

            if (isAuthority)
            {
                if (canCharge)
                {
                    float inputMW = sink.CurrentInputByType(MyResourceDistributorComponent.ElectricityId);
                    float dtHours = 10f / 60f / 3600f;
                    capStoredMWh = Math.Min(capacity, capStoredMWh + Math.Min(inputMW, capDrawMW) * dtHours);
                }

                if (Math.Abs(rangeRatio - rangeLastSynced) > 0.00001f)
                {
                    rangeLastSynced = rangeRatio;
                    chargeSettingsDirty = true;
                    SaveCapacitorStorage();
                    SyncCapacitor(true);
                }

                SaveCapacitorStorage();
            }

            capSyncTicks += 10;
            if (capSyncTicks >= 60)
            {
                capSyncTicks = 0;
                SyncCapacitor(false);
            }
        }

        private void SetCapacitorDraw(float mw)
        {
            if (Math.Abs(mw - capDrawMW) < 0.01f)
                return;

            capDrawMW = mw;
            sink.SetMaxRequiredInputByType(MyResourceDistributorComponent.ElectricityId, capDrawMW + requiredPower + (jumpDrawOn ? jumpDrawMW : 0f));
            sink.Update();
        }

        public bool TryDrainCapacitor(float mwh)
        {
            if (!isAuthority)
                return true;
            if (mwh <= 0f)
                return true;
            if (capStoredMWh + 0.0001f < mwh && !StoreFull())
                return false;

            capStoredMWh = Math.Max(0f, capStoredMWh - mwh);
            SaveCapacitorStorage();
            SyncCapacitor(true);
            return true;
        }

        private void SyncCapacitor(bool force)
        {
            if (!MyAPIGateway.Multiplayer.MultiplayerActive || !MyAPIGateway.Multiplayer.IsServer || !usesEnergyStore)
                return;
            if (!force && Math.Abs(capStoredMWh - capLastSynced) < 0.0005f)
                return;

            capLastSynced = capStoredMWh;
            var msg = new FsdCapSyncMessage { entityId = block.EntityId, storedMWh = capStoredMWh, chargeMode = chargeMode, chargingEnabled = chargingEnabled, hasChargeSettings = true, rangeRatio = rangeRatio, hasRange = true };
            MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.fsdCapSyncPacket, MyAPIGateway.Utilities.SerializeToBinary(msg));
        }

        public void ApplyCapacitorSync(FsdCapSyncMessage msg)
        {
            if (msg == null)
                return;

            capStoredMWh = Math.Max(0f, msg.storedMWh);
            if (msg.hasChargeSettings)
            {
                chargeMode = ClampChargeMode(msg.chargeMode);
                chargingEnabled = msg.chargingEnabled;
            }

            if (msg.hasRange && (MyAPIGateway.Session?.GameplayFrameCounter ?? 0) - rangeSentFrame > 60)
                rangeRatio = rangeLastSynced = msg.rangeRatio;
        }

        public void SendRangeToServer()
        {
            rangeSentFrame = MyAPIGateway.Session?.GameplayFrameCounter ?? 0;
            var msg = new FsdCapSyncMessage { entityId = block.EntityId, rangeRatio = rangeRatio, hasRange = true };
            MyAPIGateway.Multiplayer.SendMessageToServer(WarpDriveSession.fsdChargeSettingsPacket, MyAPIGateway.Utilities.SerializeToBinary(msg));
        }

        public static int ClampChargeMode(int mode)
        {
            return mode < 0 ? 0 : mode >= ChargeMinutes.Length ? ChargeMinutes.Length - 1 : mode;
        }

        public void SetChargeSettings(int mode, bool enabled)
        {
            mode = ClampChargeMode(mode);
            if (mode == chargeMode && enabled == chargingEnabled)
                return;

            chargeMode = mode;
            chargingEnabled = enabled;

            if (isAuthority)
            {
                if (!capLoaded)
                    LoadCapacitorStorage();
                chargeSettingsDirty = true;
                SaveCapacitorStorage();
                SyncCapacitor(true);
            }
            else
            {
                var msg = new FsdCapSyncMessage { entityId = block.EntityId, chargeMode = mode, chargingEnabled = enabled, hasChargeSettings = true };
                MyAPIGateway.Multiplayer.SendMessageToServer(WarpDriveSession.fsdChargeSettingsPacket, MyAPIGateway.Utilities.SerializeToBinary(msg));
            }

            block.RefreshCustomInfo();
        }

        private void LoadCapacitorStorage()
        {
            capLoaded = true;
            capEntityId = block.EntityId;
            DrivesById[capEntityId] = this;

            try
            {
                string val;
                float stored;
                if (Entity.Storage != null && Entity.Storage.TryGetValue(CapStorageGuid, out val) && !string.IsNullOrEmpty(val))
                {
                    string[] parts = val.Split('|');
                    string[] head = parts[0].Split(';');
                    if (float.TryParse(head[0], NumberStyles.Float, CultureInfo.InvariantCulture, out stored))
                        capStoredMWh = Math.Max(0f, stored);

                    int mode;
                    if (head.Length >= 3 && int.TryParse(head[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out mode))
                    {
                        chargeMode = ClampChargeMode(mode);
                        chargingEnabled = head[2] != "0";
                    }

                    float range;
                    if (head.Length >= 4 && float.TryParse(head[3], NumberStyles.Float, CultureInfo.InvariantCulture, out range))
                        rangeRatio = rangeLastSynced = MathHelper.Clamp(range, 0f, 1f);

                    float savedHeat;
                    if (head.Length >= 5 && float.TryParse(head[4], NumberStyles.Float, CultureInfo.InvariantCulture, out savedHeat) && savedHeat > 0f)
                    {
                        heat = heatSaved = savedHeat;
                        warpSystem?.Wake();
                    }

                    if (parts.Length == 4)
                        WipeSnapshot.AddRange(parts[3].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));

                    int ticks;
                    if (parts.Length >= 3 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks) && ticks > 0)
                    {
                        blackoutTicks = ticks;
                        foreach (string id in parts[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            long entityId;
                            if (long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out entityId))
                                BlackoutIds.Add(entityId);
                        }
                        blackoutSaved = true;
                    }
                }

                capLastSaved = capStoredMWh;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLineAndConsole($"[WarpDrive] Error loading capacitor storage: {ex.Message}");
            }
        }

        public void StartBlackout(GridSystem gridSystem, double seconds)
        {
            if (!isAuthority || gridSystem?.gridGroup == null)
                return;

            if (!capLoaded)
                LoadCapacitorStorage();

            foreach (var g in gridSystem.gridGroup)
            {
                var grid = g as MyCubeGrid;
                if (grid == null || grid.MarkedForClose)
                    continue;

                foreach (var fat in grid.GetFatBlocks())
                {
                    var producer = fat as IMyPowerProducer;
                    if (producer == null || !producer.IsFunctional || !producer.Enabled)
                        continue;

                    producer.Enabled = false;
                    if (!BlackoutIds.Contains(producer.EntityId))
                        BlackoutIds.Add(producer.EntityId);
                }
            }

            blackoutTicks = Math.Max(blackoutTicks, (int)(seconds * 60.0));
            SaveCapacitorStorage(true);
        }

        public void SwitchOffForWipe(GridSystem gridSystem)
        {
            if (!isAuthority || gridSystem?.gridGroup == null || WipeSnapshot.Count > 0)
                return;

            if (!capLoaded)
                LoadCapacitorStorage();

            foreach (var g in gridSystem.gridGroup)
            {
                var grid = g as MyCubeGrid;
                if (grid == null || grid.MarkedForClose)
                    continue;

                WipeSnapshot.Add("g:" + grid.EntityId.ToString(CultureInfo.InvariantCulture) + ":" + (grid.DestructibleBlocks ? "1" : "0"));
                grid.DestructibleBlocks = false;

                foreach (var fat in grid.GetFatBlocks())
                {
                    var thrust = fat as IMyThrust;
                    if (thrust != null)
                    {
                        WipeSnapshot.Add("t:" + thrust.EntityId.ToString(CultureInfo.InvariantCulture) + ":" + thrust.ThrustMultiplier.ToString("R", CultureInfo.InvariantCulture) + ":" + (thrust.Enabled ? "1" : "0"));
                        thrust.ThrustMultiplier = 0f;
                        thrust.Enabled = false;
                        continue;
                    }

                    var light = fat as IMyLightingBlock;
                    if (light != null)
                    {
                        WipeSnapshot.Add("l:" + light.EntityId.ToString(CultureInfo.InvariantCulture) + ":" + (light.Enabled ? "1" : "0"));
                        light.Enabled = false;
                    }
                }
            }

            SaveCapacitorStorage(true);
        }

        public void RestoreAfterWipe()
        {
            if (!isAuthority || WipeSnapshot.Count == 0)
                return;

            foreach (string entry in WipeSnapshot)
            {
                string[] f = entry.Split(':');
                long id;
                IMyEntity entity;
                if (f.Length < 3 || !long.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out id) || !MyAPIGateway.Entities.TryGetEntityById(id, out entity) || entity.MarkedForClose)
                    continue;

                if (f[0] == "g" && entity is MyCubeGrid)
                    ((MyCubeGrid)entity).DestructibleBlocks = f[2] == "1";
                else if (f[0] == "l" && entity is IMyLightingBlock)
                    ((IMyLightingBlock)entity).Enabled = f[2] == "1";
                else if (f[0] == "t" && f.Length == 4 && entity is IMyThrust)
                {
                    float multiplier;
                    var thrust = (IMyThrust)entity;
                    if (float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out multiplier))
                        thrust.ThrustMultiplier = multiplier;
                    thrust.Enabled = f[3] == "1";
                }
            }

            WipeSnapshot.Clear();
            SaveCapacitorStorage(true);
        }

        private void UpdateBlackout()
        {
            if (blackoutTicks <= 0 || !isAuthority)
                return;

            blackoutTicks -= 10;
            if (blackoutTicks > 0)
            {
                SaveCapacitorStorage(true);
                return;
            }

            blackoutTicks = 0;
            foreach (long id in BlackoutIds)
            {
                IMyEntity entity;
                var producer = MyAPIGateway.Entities.TryGetEntityById(id, out entity) ? entity as IMyPowerProducer : null;
                if (producer != null && !producer.Closed && producer.IsFunctional)
                    producer.Enabled = true;
            }
            BlackoutIds.Clear();
            SaveCapacitorStorage(true);
        }

        private void SaveCapacitorStorage(bool blackoutChanged = false)
        {
            if (!capLoaded || (!usesEnergyStore && !blackoutChanged && !blackoutSaved && !chargeSettingsDirty) || (!blackoutChanged && !chargeSettingsDirty && Math.Abs(capStoredMWh - capLastSaved) < 0.00001f))
                return;

            try
            {
                if (Entity.Storage == null)
                    Entity.Storage = new MyModStorageComponent();

                string val = capStoredMWh.ToString("R", CultureInfo.InvariantCulture);
                bool rangeSet = usesEnergyStore && Math.Abs(rangeRatio - 1f) > 0.00001f;
                bool hot = heat > 0f;
                if (hot || rangeSet || usesEnergyStore && (chargeMode != defaultChargeMode || !chargingEnabled))
                    val += ";" + chargeMode.ToString(CultureInfo.InvariantCulture) + ";" + (chargingEnabled ? "1" : "0");
                if (hot || rangeSet)
                    val += ";" + rangeRatio.ToString("R", CultureInfo.InvariantCulture);
                if (hot)
                    val += ";" + heat.ToString("R", CultureInfo.InvariantCulture);
                if (blackoutTicks > 0 || WipeSnapshot.Count > 0)
                    val += "|" + blackoutTicks.ToString(CultureInfo.InvariantCulture) + "|" + string.Join(",", BlackoutIds.ConvertAll(id => id.ToString(CultureInfo.InvariantCulture)));
                if (WipeSnapshot.Count > 0)
                    val += "|" + string.Join(";", WipeSnapshot);
                Entity.Storage.SetValue(CapStorageGuid, val);
                capLastSaved = capStoredMWh;
                heatSaved = heat;
                chargeSettingsDirty = false;
                blackoutSaved = blackoutTicks > 0 || WipeSnapshot.Count > 0;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLineAndConsole($"[WarpDrive] Error saving capacitor storage: {ex.Message}");
            }
        }

        public static IMyEntity ProximityDanger(MatrixD gridMatrix, GridSystem gridSystem, double gridSpeed, bool spooling = false, long fleetLeader = 0L)
        {
            IMyCubeGrid mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null || (spooling && mainGrid.Physics == null))
                return null;

            MatrixD toSeat = MatrixD.Invert(gridMatrix);
            BoundingBoxD shipBox = BoundingBoxD.CreateInvalid();
            foreach (IMyCubeGrid connectedGrid in gridSystem.gridGroup)
            {
                BoundingBox gridBox = connectedGrid.LocalAABB;
                shipBox = BoundingBoxD.CreateMerged(shipBox, new BoundingBoxD(gridBox.Min, gridBox.Max).TransformFast(connectedGrid.WorldMatrix * toSeat));
            }

            Vector3D center = Vector3D.Transform(shipBox.Center, gridMatrix);
            Vector3D forward = gridMatrix.Forward;
            double pathWidth = shipBox.HalfExtents.X * 1.2;
            double pathHeight = shipBox.HalfExtents.Y * 1.2;
            LineD path = new LineD(center - forward * shipBox.HalfExtents.Z, center + forward * (shipBox.HalfExtents.Z + Math.Max(500.0, gridSpeed)));
            var pathBox = new MyOrientedBoundingBoxD((path.From + path.To) / 2, new Vector3D(pathWidth, pathHeight, path.Length / 2), Quaternion.CreateFromRotationMatrix(gridMatrix));

            IMyShipController localSeat = MyAPIGateway.Session.Player?.Character?.Parent as IMyShipController;
            if (WarpDriveSession.instance.debugDraw && localSeat?.CubeGrid != null && gridSystem.Contains((MyCubeGrid)localSeat.CubeGrid))
            {
                var boxCorners = new Vector3D[8];
                for (int i = 0; i < 8; i++)
                    boxCorners[i] = pathBox.Center + gridMatrix.Right * ((i & 1) == 0 ? -pathWidth : pathWidth) + gridMatrix.Up * ((i & 2) == 0 ? -pathHeight : pathHeight) + forward * ((i & 4) == 0 ? -path.Length / 2 : path.Length / 2);

                for (int i = 0; i < 8; i++)
                {
                    for (int bit = 1; bit < 8; bit <<= 1)
                    {
                        if ((i & bit) == 0)
                            debugDraw.Add(new LineD(boxCorners[i], boxCorners[i | bit]));
                    }
                }
            }

            if (!WarpDriveSession.instance.debugProx)
                return null;

            var sphere = new BoundingSphereD(pathBox.Center, pathBox.HalfExtent.Length());
            List<IMyEntity> entList = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere);

            if (entList == null || entList.Count == 0)
                return null;

            var attachedList = new List<IMyCubeGrid>();

            //gets subgrids and locked landing gear to ignore
            MyAPIGateway.GridGroups.GetGroup(mainGrid, GridLinkTypeEnum.Physical, attachedList);

            foreach (var ent in entList)
            {
                var character = ent as IMyCharacter;
                var zone = ent as MySafeZone;
                if (character != null)
                {
                    if (spooling || character.IsDead)
                        continue;
                }
                else if (zone == null || Settings.instance.AllowInSafeZone || !zone.Enabled)
                {
                if (!(ent is MyCubeGrid && ent.Physics != null || ent is MyVoxelMap))
                        continue;

                //asteroids ignored over 20km/s
                if (!spooling && ent is MyVoxelMap && gridSpeed >= 333.333)
                    continue;

                if (attachedList.Contains(ent as IMyCubeGrid))
                    continue;

                if (fleetLeader != 0L && ent is IMyCubeGrid && FleetJumpSystem.IsSameFleet(mainGrid.EntityId, ent.EntityId, fleetLeader))
                    continue;
                }
                else if (zone.Shape == MySafeZoneShape.Sphere)
                    {
                    var zoneSphere = new BoundingSphereD(ent.GetPosition(), zone.Radius);
                    if (pathBox.Intersects(ref zoneSphere))
                        return ent;

                    continue;
                }

                var obstacleBox = new MyOrientedBoundingBoxD(new BoundingBoxD(ent.LocalAABB.Min, ent.LocalAABB.Max), ent.WorldMatrix);

                if (!pathBox.Intersects(ref obstacleBox))
                    continue;

                if (!(ent is MyVoxelMap))
                    return ent;

                IMyVoxelBase asteroid = (IMyVoxelBase)ent;
                double widestSide = Math.Max(pathWidth, pathHeight);
                int coarseLod = Math.Max(3, Math.Min(5, (int)Math.Ceiling(Math.Log(widestSide / 4, 2))));
                int fineLod = coarseLod - 3;
                double coarseSize = 1 << coarseLod;
                double fineSize = 1 << fineLod;
                Vector3D storageOrigin = asteroid.PositionLeftBottomCorner;
                Vector3I coarseLimit = (asteroid.Storage.Size >> coarseLod) - 1;
                int segments = (int)Math.Ceiling(path.Length / (2 * widestSide));
                double segmentLength = path.Length / segments;
                Vector3D segmentExtent = Vector3D.Abs(gridMatrix.Right * pathWidth) + Vector3D.Abs(gridMatrix.Up * pathHeight) + Vector3D.Abs(forward * (segmentLength / 2));

                for (int segment = 0; segment < segments; segment++)
                {
                    Vector3D segmentCenter = path.From + forward * (segmentLength * (segment + 0.5));
                    Vector3I coarseMin = Vector3I.Max(Vector3I.Floor((segmentCenter - segmentExtent - storageOrigin) / coarseSize), Vector3I.Zero);
                    Vector3I coarseMax = Vector3I.Min(Vector3I.Floor((segmentCenter + segmentExtent - storageOrigin) / coarseSize), coarseLimit);
                    if (coarseMin.X > coarseMax.X || coarseMin.Y > coarseMax.Y || coarseMin.Z > coarseMax.Z)
                        continue;

                    coarseRock.Resize(coarseMin, coarseMax);
                    asteroid.Storage.ReadRange(coarseRock, MyStorageDataTypeFlags.Content, coarseLod, coarseMin, coarseMax);

                    for (int z = 0; z <= coarseMax.Z - coarseMin.Z; z++)
                    {
                        for (int y = 0; y <= coarseMax.Y - coarseMin.Y; y++)
                        {
                            for (int x = 0; x <= coarseMax.X - coarseMin.X; x++)
                            {
                                byte content = coarseRock.Content(x, y, z);
                                if (content == 0)
                                    continue;

                                Vector3I coarseCell = coarseMin + new Vector3I(x, y, z);
                                Vector3D cellMin = storageOrigin + coarseCell * coarseSize;
                                var cellBox = new BoundingBoxD(cellMin, cellMin + coarseSize);
                                if (!pathBox.Intersects(ref cellBox))
                                    continue;

                                if (content == byte.MaxValue)
                                return ent;

                                Vector3I fineMin = coarseCell * 8;
                                Vector3I fineMax = fineMin + 7;
                                fineRock.Resize(fineMin, fineMax);
                                asteroid.Storage.ReadRange(fineRock, MyStorageDataTypeFlags.Content, fineLod, fineMin, fineMax);

                                for (int fz = 0; fz < 8; fz++)
                                {
                                    for (int fy = 0; fy < 8; fy++)
                                    {
                                        for (int fx = 0; fx < 8; fx++)
                                        {
                                            if (fineRock.Content(fx, fy, fz) <= 127)
                                                continue;

                                            Vector3D rockPoint = storageOrigin + (fineMin + new Vector3I(fx, fy, fz)) * fineSize + fineSize / 2;
                                            if (pathBox.Contains(ref rockPoint))
                                                return ent;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            return null;
        }

        public static bool EnemyProximityCharge(IMyCubeGrid warpGrid)
        {
            if (warpGrid == null || warpGrid.Physics == null || Settings.instance == null)
                return false;

            long warpGridOwner = (warpGrid.BigOwners != null && warpGrid.BigOwners.Count > 0) ? warpGrid.BigOwners[0] : 0L;
            if (warpGridOwner == 0L)
                return false;

            var warpGridFaction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(warpGridOwner);
            if (warpGridFaction == null)
                return false;

            var sphere = new BoundingSphereD(warpGrid.PositionComp.GetPosition(), Settings.instance.DetectEnemyGridInRange);
            var entList = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere);

            if (entList == null || entList.Count == 0)
                return false;

            var attachedList = new List<IMyCubeGrid>();

            MyAPIGateway.GridGroups.GetGroup(warpGrid, GridLinkTypeEnum.Physical, attachedList);

            foreach (var ent in entList)
            {
                var foundGrid = ent as MyCubeGrid;
                if (foundGrid == null || attachedList.Contains(foundGrid))
                    continue;

                long foundGridOwner = (foundGrid.BigOwners != null && foundGrid.BigOwners.Count > 0) ? foundGrid.BigOwners[0] : 0L;
                if (foundGridOwner == 0L || foundGridOwner == warpGridOwner)
                    continue;

                var foundGridFaction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(foundGridOwner);
                if (foundGridFaction == null || foundGridFaction.FactionId == warpGridFaction.FactionId)
                    continue;

                if (MyAPIGateway.Session.Factions.GetRelationBetweenFactions(foundGridFaction.FactionId, warpGridFaction.FactionId) == MyRelationsBetweenFactions.Enemies && GridPowered(foundGrid))
                    return true;
            }

            return false;
        }

        private static bool GridPowered(MyCubeGrid grid)
        {
            if (grid == null)
                return false;

            foreach (MyCubeBlock enemyBlock in grid.GetFatBlocks())
            {
                var producer = enemyBlock as Sandbox.ModAPI.Ingame.IMyPowerProducer;
                if (producer != null && producer.IsWorking)
                    return true;
            }

            return false;
        }

        private void OnSystemInvalidated(WarpSystem system)
        {
            if (block.MarkedForClose || block.CubeGrid.MarkedForClose)
                return;

            NeedsUpdate |= MyEntityUpdateEnum.BEFORE_NEXT_FRAME;
        }

        public override void UpdateOnceBeforeFrame()
        {
            if (WarpDriveSession.instance != null)
                SetWarpSystem(WarpDriveSession.instance.GetWarpSystem(this));
        }

        public void SetWarpSystem(WarpSystem system)
        {
            if (system == null || ReferenceEquals(warpSystem, system))
                return;

            if (warpSystem != null)
                warpSystem.OnSystemInvalidatedAction -= OnSystemInvalidated;

            warpSystem = system;
            warpSystem.OnSystemInvalidatedAction += OnSystemInvalidated;
        }

        public override bool Equals(object obj)
        {
            var drive = obj as WarpDrive;

            return drive != null && EqualityComparer<IMyFunctionalBlock>.Default.Equals(block, drive.block);
        }

        public override int GetHashCode()
        {
            return 957606482 + EqualityComparer<IMyFunctionalBlock>.Default.GetHashCode(block);
        }
    }
}
