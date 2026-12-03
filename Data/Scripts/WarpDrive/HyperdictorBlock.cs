using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Common.ObjectBuilders.Definitions;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character.Components;
using Sandbox.Game.EntityComponents;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.ObjectBuilders;
using VRage.Utils;
using VRageMath;
using Sandbox.ModAPI.Interfaces.Terminal;

namespace WarpDriveMod
{
    public enum HyperdictorState
    {
        inactive,
        startingUp,
        ready,
        notReady
    }

    [MyEntityComponentDescriptor(typeof(MyObjectBuilder_UpgradeModule), false, "HyperdictorLarge")]
    public class HyperdictorBlock : MyGameLogicComponent
    {
        public const string gravityInterference = "GRAVITY INTERFERENCE DETECTED";
        public static readonly Guid StorageGuid = new Guid("4A911765-7489-4D2A-885E-5CE20BBE8D71");

        public const float idleDrawMW = 10.0f;
        public const float storeCapacityMWh = 150.0f;
        public const float lowShotMWh = 50.0f;
        public const float highShotMWh = 150.0f;
        public const double lowFieldRadius = 120000.0;
        public const double highFieldRadius = 250000.0;
        public const int startupTotalTicks = 10 * 60;
        public const float maxSpeedMps = 1.0f;
        public static readonly float[] ChargeMinutes = { 40f, 20f, 10f };
        public const int defaultChargeMode = 1;

        public IMyFunctionalBlock block { get; private set; }
        public MyCubeGrid mainGrid => block?.CubeGrid as MyCubeGrid;

        public HyperdictorState state { get; private set; } = HyperdictorState.inactive;

        public float storedMWh { get; private set; }
        public float storedChargeRatio => storedMWh / storeCapacityMWh;
        public int startupTicksLeft { get; private set; } = startupTotalTicks;
        public bool activeOn { get; private set; }
        public bool highField { get; private set; }
        public int chargeMode { get; private set; } = defaultChargeMode;
        public bool chargingEnabled { get; private set; } = true;

        public double fieldRadiusMeters => highField ? highFieldRadius : lowFieldRadius;
        public float shotMWh => highField ? highShotMWh : lowShotMWh;
        public float chargeDrawMW => storeCapacityMWh / (ChargeMinutes[chargeMode] / 60f);

        public bool isReady => state == HyperdictorState.ready;
        public bool isBusy { get; set; } = false;

        public bool canFire
        {
            get
            {
                return isReady && !isBusy && block != null && !block.MarkedForClose && block.IsFunctional && block.Enabled;
            }
        }

        private MyResourceSinkComponent sink;
        private MyEntity3DSoundEmitter chargeEmitter;
        private MyEntity3DSoundEmitter localEmitter;
        private MyEntity3DSoundEmitter reactorEmitter;

        private int syncTick = 0;
        private bool registeredWithSession = false;
        private bool idleDrawOn;
        private int idleDrawStartTick;
        private bool charging;
        private float requiredMW;
        private bool inGravity;
        private int gravityCheckTick;
        private static readonly string[] emissiveNames = { "Emissive", "Emissive0", "Emissive1", "Emissive2", "Emissive3" };
        private Color emissiveColor;
        private bool emissiveFunctional;

        public override void Init(MyObjectBuilder_EntityBase objectBuilder)
        {
            base.Init(objectBuilder);
            NeedsUpdate |= MyEntityUpdateEnum.EACH_FRAME | MyEntityUpdateEnum.BEFORE_NEXT_FRAME;

            block = Entity as IMyFunctionalBlock;
            if (block == null) return;

            InitPowerSink();

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                block.AppendingCustomInfo += OnAppendingCustomInfo;
            }
        }

        private void InitPowerSink()
        {
            sink = new MyResourceSinkComponent();
            sink.Init(
                MyStringHash.GetOrCompute("Charging"),
                0f,
                ComputeRequiredPower,
                (MyCubeBlock)Entity);

            Entity.Components.Add(sink);
            sink.Update();
        }

        private float ComputeRequiredPower()
        {
            return requiredMW;
        }

        // Idle draw while Active is on (start-up and ready), plus the store's charge draw.
        private void UpdatePowerRequest()
        {
            bool runs = block.IsFunctional && block.Enabled;
            bool idle = runs && activeOn;
            charging = runs && chargingEnabled && storedMWh < storeCapacityMWh - 0.0001f;

            if (idle != idleDrawOn)
            {
                idleDrawOn = idle;
                idleDrawStartTick = MyAPIGateway.Session?.GameplayFrameCounter ?? 0;
            }

            float mw = (idle ? idleDrawMW : 0f) + (charging ? chargeDrawMW : 0f);
            if (Math.Abs(mw - requiredMW) > 0.0001f)
            {
                requiredMW = mw;
                sink.SetMaxRequiredInputByType(MyResourceDistributorComponent.ElectricityId, mw);
            }
            sink.Update();
        }

        private float InputMW => sink?.CurrentInputByType(MyResourceDistributorComponent.ElectricityId) ?? 0f;

        // The first 10 ticks after the idle draw starts give the grid time to answer.
        private bool IdlePowerOk()
        {
            return (MyAPIGateway.Session?.GameplayFrameCounter ?? 0) - idleDrawStartTick < 10 || InputMW >= idleDrawMW - 0.001f;
        }

        public override void UpdateOnceBeforeFrame()
        {
            base.UpdateOnceBeforeFrame();
            LoadStorageData();
            HyperdictorControls.RegisterControls();
            HyperdictionSession.instance?.RegisterHyperdictor(this);
            registeredWithSession = true;
        }

        public override void UpdateBeforeSimulation()
        {
            base.UpdateBeforeSimulation();

            if (block == null || block.MarkedForClose) return;

            if (!registeredWithSession && HyperdictionSession.instance != null)
            {
                HyperdictionSession.instance.RegisterHyperdictor(this);
                registeredWithSession = true;
            }

            UpdatePowerRequest();

            if (NetAuthority.isAuthority)
            {
                UpdateServerState();
            }

            UpdateAudioAndEffects();

            syncTick++;
            if (syncTick % 10 == 0 && !MyAPIGateway.Utilities.IsDedicated)
            {
                block.RefreshCustomInfo();
                UpdateEmissives();
            }
            if (syncTick % 60 == 0)
            {
                if (MyAPIGateway.Multiplayer.IsServer)
                {
                    SyncStateToClients();
                }
                SaveStorageData();
            }
        }

        private void UpdateServerState()
        {
            HyperdictorState previous = state;

            if (!block.IsFunctional && storedMWh > 0f)
            {
                storedMWh = 0f;
                NotifyShip("HYPERDICTOR DAMAGED - STORED CHARGE LOST", "Red");
            }

            if (charging)
            {
                float toStore = Math.Min(Math.Max(0f, InputMW - (idleDrawOn ? idleDrawMW : 0f)), chargeDrawMW);
                storedMWh = Math.Min(storeCapacityMWh, storedMWh + toStore / 60f / 3600f);
            }

            if (!activeOn)
            {
                state = HyperdictorState.inactive;
                startupTicksLeft = startupTotalTicks;
            }
            else if (!block.IsFunctional || !block.Enabled || !IdlePowerOk())
            {
                state = HyperdictorState.startingUp;
                startupTicksLeft = startupTotalTicks;
            }
            else if (startupTicksLeft > 0)
            {
                state = HyperdictorState.startingUp;
                startupTicksLeft--;
            }
            else
            {
                state = ReadyBlocker() == null ? HyperdictorState.ready : HyperdictorState.notReady;
            }

            if (state != previous)
            {
                if (state == HyperdictorState.ready)
                {
                    PlayEngagedSound();
                    NotifyShip($"HYPERDICTOR READY - {fieldRadiusMeters / 1000.0:0.#} KM RADIUS FIELD ACTIVE", "Green");
                }
                else if (previous == HyperdictorState.ready && activeOn)
                {
                    string reason = state == HyperdictorState.startingUp ? (block.IsFunctional && block.Enabled ? "POWER LOST" : "BLOCK OFFLINE") : ReadyBlocker();
                    NotifyShip(reason == gravityInterference ? reason : "HYPERDICTOR NOT READY - " + reason, "Red");
                }
                SyncStateToClients();
            }
        }

        // Why an active, started-up Hyperdictor can't fire right now, or null when it can.
        public string ReadyBlocker()
        {
            string ftl = FtlBlocker();
            if (ftl.Length > 0)
                return ftl;
            if (!IsGridStationary())
                return "SHIP MOVING";
            if (InNaturalGravity())
                return gravityInterference;
            if (storedMWh < shotMWh - 0.0001f)
                return "INSUFFICIENT CHARGE";
            return null;
        }

        public string FtlBlocker()
        {
            var grid = mainGrid;
            var session = WarpDriveSession.instance;
            if (grid == null || session == null)
                return "";

            WarpSystem ws = session.GetGridWarpSystem(grid);
            if (ws != null && ws.warpState == WarpSystem.State.active)
                return "IN SUPERCRUISE";

            foreach (var hs in session.HyperspaceSystems)
            {
                if (hs != null && (hs.state == HyperspaceSystem.HyperState.countdown || hs.state == HyperspaceSystem.HyperState.active)
                    && hs.gridSystem != null && hs.gridSystem.Contains(grid))
                    return "IN HYPERSPACE";
            }

            foreach (var cap in session.CapitalFSDSystems)
            {
                if (cap != null && cap.state >= CapitalFSD.CapState.engageRiser && cap.state <= CapitalFSD.CapState.jumpOut
                    && cap.gridSystem != null && cap.gridSystem.Contains(grid))
                    return "IN HYPERSPACE";
            }

            return "";
        }

        public bool IsGridStationary()
        {
            var grid = mainGrid;
            if (grid == null || grid.Physics == null) return false;

            return grid.Physics.LinearVelocity.LengthSquared() < maxSpeedMps * maxSpeedMps;
        }

        // Any natural gravity at the block stops it; checked every 10 ticks.
        public bool InNaturalGravity()
        {
            int now = MyAPIGateway.Session?.GameplayFrameCounter ?? 0;
            if (now - gravityCheckTick >= 10 || now < gravityCheckTick)
            {
                gravityCheckTick = now;
                float interference;
                inGravity = MyAPIGateway.Physics.CalculateNaturalGravityAt(block.GetPosition(), out interference).LengthSquared() > 0.000001;
            }
            return inGravity;
        }

        public void ApplySetting(HyperdictorSetting setting, int value, long playerId)
        {
            switch (setting)
            {
                case HyperdictorSetting.active:
                    if (activeOn == (value != 0))
                        return;
                    activeOn = value != 0;
                    startupTicksLeft = startupTotalTicks;
                    if (activeOn)
                        NotifyPlayer(playerId, $"HYPERDICTOR STARTING UP - READY IN {startupTotalTicks / 60} S", "White");
                    else
                    {
                        PlaySpoolDownSound();
                        NotifyPlayer(playerId, "HYPERDICTOR DEACTIVATED", "White");
                    }
                    break;
                case HyperdictorSetting.highField:
                    highField = value != 0;
                    break;
                case HyperdictorSetting.chargeMode:
                    chargeMode = MathHelper.Clamp(value, 0, ChargeMinutes.Length - 1);
                    break;
                case HyperdictorSetting.charging:
                    chargingEnabled = value != 0;
                    break;
            }

            SaveStorageData();
            SyncStateToClients();
            block.RefreshCustomInfo();
        }

        // Called by the session when this Hyperdictor fires: the shot's charge is spent whatever it caught.
        public void SpendShot()
        {
            storedMWh = Math.Max(0f, storedMWh - shotMWh);
            SaveStorageData();
            SyncStateToClients();
        }

        public void OnVictimDropped()
        {
            NotifyShip("HYPERDICTION COMPLETE - TARGET PULLED FROM HYPERSPACE", "Green");
        }

        private void UpdateAudioAndEffects()
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;

            Vector3D blockPos = block.GetPosition();

            if (charging && InputMW > (idleDrawOn ? idleDrawMW : 0f) + 0.01f)
            {
                    if (chargeEmitter == null)
                    {
                        chargeEmitter = new MyEntity3DSoundEmitter((MyEntity)block);
                        chargeEmitter.CanPlayLoopSounds = true;
                    }

                    chargeEmitter.SetPosition(blockPos);
                    if (!chargeEmitter.IsPlaying)
                    {
                        chargeEmitter.PlaySound(WarpSound.HyperdictorCharge, true);
                    }
                }
                else
                {
                    StopChargeLoopSound();
                }

            if (state == HyperdictorState.ready)
            {
                if (reactorEmitter == null)
                {
                    reactorEmitter = new MyEntity3DSoundEmitter((MyEntity)block);
                    reactorEmitter.CanPlayLoopSounds = true;
                }

                reactorEmitter.SetPosition(blockPos);
                if (!reactorEmitter.IsPlaying)
                    reactorEmitter.PlaySound(WarpSound.HyperdictorReactor, true);
            }
            else
            {
                StopReactorSound(false);
            }
        }

        private void StopReactorSound(bool immediate)
        {
            if (reactorEmitter != null && reactorEmitter.IsPlaying)
                reactorEmitter.StopSound(immediate);
        }

        private void StopChargeLoopSound()
        {
            if (chargeEmitter != null && chargeEmitter.IsPlaying)
            {
                chargeEmitter.StopSound(true);
            }
        }

        private void PlaySpoolDownSound()
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;

            if (localEmitter == null)
                localEmitter = new MyEntity3DSoundEmitter((MyEntity)block);

            localEmitter.SetPosition(block.GetPosition());
            localEmitter.PlaySound(WarpSound.SpoolDown, false);
        }

        private void PlayEngagedSound()
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;

            if (localEmitter == null)
                localEmitter = new MyEntity3DSoundEmitter((MyEntity)block);

            localEmitter.SetPosition(block.GetPosition());
            localEmitter.PlaySound(WarpSound.HyperdictorEngaged, false);
        }

        // The EMP blast at the Hyperdictor when it fires (every machine plays it; the server sends it on).
        public void PlayFireEffect()
        {
            if (MyAPIGateway.Utilities.IsDedicated || block == null) return;

            Vector3D pos = block.GetPosition();
            MatrixD matrix = MatrixD.CreateTranslation(pos);
            MyParticleEffect effect;
            if (MyParticlesManager.TryCreateParticleEffect(HyperdictorFx.empParticle, ref matrix, ref pos, uint.MaxValue, out effect))
                effect.UserScale = HyperdictorFx.empParticleScale;

            if (localEmitter == null)
                localEmitter = new MyEntity3DSoundEmitter((MyEntity)block);

            localEmitter.SetPosition(pos);
            localEmitter.PlaySound(WarpSound.HyperdictorEmp, false);
        }

        private void OnAppendingCustomInfo(IMyTerminalBlock block, StringBuilder sb)
        {
            sb.AppendLine("Current Required Power: " + requiredMW.ToString("N") + " MW");
            sb.AppendLine("Capacitor Charge: " + storedMWh.ToString("N1") + " / " + storeCapacityMWh.ToString("N1") + " MWh");
            sb.AppendLine("Field Radius: " + (fieldRadiusMeters / 1000.0).ToString("N0") + "km");
            sb.AppendLine("Shot Cost: " + shotMWh.ToString("N0") + " MWh");
            sb.AppendLine("Status: " + StatusText());
        }

        private void UpdateEmissives()
        {
            Color color;
            if (!block.IsWorking)
                color = new Color(255, 0, 0);
            else if (activeOn)
                color = charging ? new Color(0, 180, 180) : new Color(0, 255, 0);
            else
                color = new Color(255, 255, 0);

            if (color == emissiveColor && block.IsFunctional == emissiveFunctional)
                return;

            emissiveColor = color;
            emissiveFunctional = block.IsFunctional;
            foreach (string name in emissiveNames)
                ((MyCubeBlock)Entity).SetEmissiveParts(name, color, 1f);
        }

        private string StatusText()
        {
            switch (state)
            {
                case HyperdictorState.startingUp:
                    return "Starting Up (" + ((startupTicksLeft + 59) / 60).ToString("0") + "s)";
                case HyperdictorState.ready:
                    return isBusy ? "Firing" : "Ready";
                case HyperdictorState.notReady:
                    string blocker = ReadyBlocker();
                    if (blocker == null)
                        return "Ready";
                    return blocker == gravityInterference ? TitleCase(blocker) : "Not Ready (" + TitleCase(blocker) + ")";
                default:
                    return "Inactive";
            }
        }

        private static string TitleCase(string text)
        {
            var sb = new StringBuilder(text.Length);
            bool start = true;
            foreach (char c in text)
            {
                sb.Append(start ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                start = c == ' ';
            }
            return sb.ToString();
        }

        public void NotifyShip(string message, string font = "White")
        {
            if (mainGrid == null) return;
            HudEvents.Post(mainGrid.EntityId, 0L, message, HudEvents.Classify(message, font), HudRoute.Server, 4f);
        }

        private void NotifyPlayer(long playerId, string message, string font = "White")
        {
            if (playerId <= 0) return;
            HudEvents.Post(mainGrid != null ? mainGrid.EntityId : 0L, playerId, message, HudEvents.Classify(message, font), HudRoute.Server, 3f);
        }

        private void SyncStateToClients()
        {
            if (!MyAPIGateway.Multiplayer.IsServer) return;

            var msg = new HyperdictorSyncMessage
            {
                entityId = block.EntityId,
                state = (int)state,
                storedMWh = storedMWh,
                startupTicksLeft = startupTicksLeft,
                chargeMode = chargeMode,
                chargingEnabled = chargingEnabled,
                activeOn = activeOn,
                highField = highField
            };

            byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
            MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.hyperdictorSyncPacket, data);
        }

        public void ApplyServerSync(HyperdictorSyncMessage msg)
        {
            if (msg == null) return;

            HyperdictorState previous = state;
            state = (HyperdictorState)msg.state;
            storedMWh = MathHelper.Clamp(msg.storedMWh, 0f, storeCapacityMWh);
            startupTicksLeft = msg.startupTicksLeft;
            chargeMode = MathHelper.Clamp(msg.chargeMode, 0, ChargeMinutes.Length - 1);
            chargingEnabled = msg.chargingEnabled;
            activeOn = msg.activeOn;
            highField = msg.highField;

            if (previous != state)
            {
                if (state == HyperdictorState.ready)
                    PlayEngagedSound();
                else if (state == HyperdictorState.inactive && previous != HyperdictorState.inactive)
                    PlaySpoolDownSound();
            }
        }

        // A client's terminal change shows at once on that client, then goes to the server.
        public void SetLocal(HyperdictorSetting setting, int value)
        {
            switch (setting)
            {
                case HyperdictorSetting.active: activeOn = value != 0; break;
                case HyperdictorSetting.highField: highField = value != 0; break;
                case HyperdictorSetting.chargeMode: chargeMode = MathHelper.Clamp(value, 0, ChargeMinutes.Length - 1); break;
                case HyperdictorSetting.charging: chargingEnabled = value != 0; break;
            }
            block.RefreshCustomInfo();
        }

        private string lastSaved;

        // Storage: "2;stored;chargeMode;charging;active;highField". Anything else (older builds) starts empty with the defaults.
        private void LoadStorageData()
        {
            try
            {
                string val;
                if (Entity.Storage != null && Entity.Storage.TryGetValue(StorageGuid, out val) && !string.IsNullOrEmpty(val))
                {
                    string[] parts = val.Split(';');
                    var ci = System.Globalization.CultureInfo.InvariantCulture;
                    float stored;
                    int mode;
                    if (parts.Length >= 6 && parts[0] == "2"
                        && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, ci, out stored)
                        && int.TryParse(parts[2], System.Globalization.NumberStyles.Integer, ci, out mode))
                    {
                        storedMWh = MathHelper.Clamp(stored, 0f, storeCapacityMWh);
                        chargeMode = MathHelper.Clamp(mode, 0, ChargeMinutes.Length - 1);
                        chargingEnabled = parts[3] == "1";
                        activeOn = parts[4] == "1";
                        highField = parts[5] == "1";
                    }
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLineAndConsole($"[HyperdictorBlock] Error loading storage: {ex.Message}");
            }

            lastSaved = StorageText();
        }

        private string StorageText()
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            return "2;" + storedMWh.ToString("R", ci) + ";" + chargeMode.ToString(ci) + ";" + (chargingEnabled ? "1" : "0") + ";" + (activeOn ? "1" : "0") + ";" + (highField ? "1" : "0");
        }

        private void SaveStorageData()
        {
            if (!NetAuthority.isAuthority || lastSaved == null)
                return;

            string text = StorageText();
            if (text == lastSaved)
                return;

            try
            {
                if (Entity.Storage == null)
                    Entity.Storage = new MyModStorageComponent();

                Entity.Storage.SetValue(StorageGuid, text);
                lastSaved = text;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLineAndConsole($"[HyperdictorBlock] Error saving storage: {ex.Message}");
            }
        }

        public override void Close()
        {
            SaveStorageData();
            StopChargeLoopSound();
            StopReactorSound(true);
            if (localEmitter != null && localEmitter.IsPlaying)
                localEmitter.StopSound(true);

            if (registeredWithSession && HyperdictionSession.instance != null)
                HyperdictionSession.instance.UnregisterHyperdictor(this);

            if (!MyAPIGateway.Utilities.IsDedicated && block != null)
                block.AppendingCustomInfo -= OnAppendingCustomInfo;

            base.Close();
        }
    }

    public enum HyperdictorSetting
    {
        active = 0,
        highField = 1,
        chargeMode = 2,
        charging = 3
    }

    // The EMP blast the Hyperdictor sets off when it fires: the game's Prototech Microwave Emitter discharge (EntityComponents,
    // EmpEntityComponent LargeBlockPrototechMicroEmitter).
    public static class HyperdictorFx
    {
        public const string empParticle = "Explosion_Prototech_Microwave_Large";
        public const float empParticleScale = 1f;
        private static MyEntity3DSoundEmitter hudEmitter;
        private static IMyEntity hudEmitterOwner;
        private static long hudStopTick = -1;
        private static readonly List<MyCubeGrid> disruptedGrids = new List<MyCubeGrid>();
        private static readonly List<MyEmpCharacterComponent> disruptedCharacters = new List<MyEmpCharacterComponent>();
        private static readonly List<IMyPlayer> players = new List<IMyPlayer>();
        private static long disruptEndTick = -1;

        public static void Knockout(IHyperdictionVictim victim)
        {
            PlayHudGlitchIfAboard(victim);

            if (!MyAPIGateway.Multiplayer.IsServer || victim?.gridSystem == null)
                return;

            foreach (var g in victim.gridSystem.gridGroup)
            {
                var grid = g as MyCubeGrid;
                if (grid == null || grid.MarkedForClose)
                    continue;
                grid.SetElectricityDisrupted(true);
                if (!disruptedGrids.Contains(grid))
                    disruptedGrids.Add(grid);
            }

            var main = victim.gridSystem.mainGrid;
            players.Clear();
            MyAPIGateway.Players.GetPlayers(players);
            foreach (var player in players)
            {
                var character = player.Character;
                if (character == null || character.IsDead)
                    continue;
                var seat = character.Parent as IMyCubeBlock;
                bool aboard = seat != null ? victim.gridSystem.Contains((MyCubeGrid)seat.CubeGrid)
                    : main != null && main.PositionComp.WorldAABB.Contains(character.GetPosition()) != ContainmentType.Disjoint;
                if (!aboard)
                    continue;
                var emp = ((MyEntity)character).Components.Get<MyEmpCharacterComponent>();
                if (emp == null)
                    continue;
                emp.SetDisrupted(true);
                if (!disruptedCharacters.Contains(emp))
                    disruptedCharacters.Add(emp);
            }
            players.Clear();

            disruptEndTick = (WarpDriveSession.instance?.runtime ?? 0L) + (long)(HyperdictionRules.aftermathSeconds * 60.0);
        }

        private static void ClearDisruption()
        {
            foreach (var grid in disruptedGrids)
                if (grid != null && !grid.MarkedForClose)
                    grid.SetElectricityDisrupted(false);
            foreach (var emp in disruptedCharacters)
                emp?.SetDisrupted(false);
            disruptedGrids.Clear();
            disruptedCharacters.Clear();
            disruptEndTick = -1;
        }

        public static void PlayHudGlitchIfAboard(IHyperdictionVictim victim)
        {
            if (MyAPIGateway.Utilities.IsDedicated || victim?.gridSystem == null)
                return;

            var character = MyAPIGateway.Session?.Player?.Character;
            var seat = MyAPIGateway.Session?.Player?.Controller?.ControlledEntity?.Entity as IMyCubeBlock ?? character?.Parent as IMyCubeBlock;
            if (character == null || seat == null || !victim.gridSystem.Contains((MyCubeGrid)seat.CubeGrid))
                return;

            if (hudEmitter == null || hudEmitterOwner != character)
            {
                hudEmitter = new MyEntity3DSoundEmitter((MyEntity)character);
                hudEmitterOwner = character;
            }
            hudEmitter.PlaySound(WarpSound.HyperdictorHudGlitch, true, force2D: true, alwaysHearOnRealistic: true);
            hudStopTick = (WarpDriveSession.instance?.runtime ?? 0L) + (long)(HyperdictionRules.aftermathSeconds * 60.0);
        }

        public static void Update()
        {
            long now = WarpDriveSession.instance?.runtime ?? 0L;
            if (disruptEndTick >= 0 && now >= disruptEndTick)
                ClearDisruption();

            if (hudStopTick < 0 || now < hudStopTick)
                return;

            hudStopTick = -1;
            if (hudEmitter != null && hudEmitter.IsPlaying)
                hudEmitter.StopSound(true);
        }

        public static void Unload()
        {
            if (MyAPIGateway.Multiplayer?.IsServer == true)
                ClearDisruption();
            if (hudEmitter != null && hudEmitter.IsPlaying)
                hudEmitter.StopSound(true);
            hudEmitter = null;
            hudEmitterOwner = null;
            hudStopTick = -1;
        }
    }

    public static class HyperdictionRules
    {
        public const double aftermathSeconds = 10.0;

        private static readonly Dictionary<long, long> LockoutUntilTick = new Dictionary<long, long>();

        public static void Unload()
        {
            LockoutUntilTick.Clear();
        }

        public static void StartLockout(MyCubeGrid mainGrid)
        {
            var session = WarpDriveSession.instance;
            if (mainGrid == null || session == null)
                return;

            LockoutUntilTick[mainGrid.EntityId] = session.runtime + (long)(30.0 * 60.0);
        }

        public static double LockoutSecondsLeft(MyCubeGrid mainGrid)
        {
            var session = WarpDriveSession.instance;
            long until;
            if (mainGrid == null || session == null || !LockoutUntilTick.TryGetValue(mainGrid.EntityId, out until))
                return 0.0;

            long left = until - session.runtime;
            if (left <= 0L)
            {
                LockoutUntilTick.Remove(mainGrid.EntityId);
                return 0.0;
            }
            return left / 60.0;
        }

        public static string JumpBlocker(MyCubeGrid mainGrid, bool hyperspace)
        {
            if (mainGrid == null)
                return null;

            double left = LockoutSecondsLeft(mainGrid);
            if (left > 0.0)
                return "FSD LOCKED OUT AFTER HYPERDICTION - " + (int)Math.Ceiling(left) + " S";

            if (hyperspace)
            {
                var session = HyperdictionSession.instance;
                if (session != null && session.IsInsideEnemyField(mainGrid))
                    return "HYPERDICTION FIELD ACTIVE - HYPERSPACE JUMP BLOCKED";
            }
            return null;
        }

        public static void Close()
        {
            LockoutUntilTick.Clear();
        }
    }

    public interface IHyperdictionVictim
    {
        MyCubeGrid hyperdictionGrid { get; }
        GridSystem gridSystem { get; }
        HyperdictionSequence hyperdiction { get; }
        bool canBeHyperdicted { get; }
        bool BeginHyperdiction(int seed, Vector3D dropPos);
        void AbortHyperdiction();
        void HyperdictionDrop();
    }

    public enum HyperdictionMessageKind
    {
        start = 0,
        abort = 1,
        drop = 2,
        fire = 3
    }

    public class HyperdictionSession
    {
        public static HyperdictionSession instance { get; private set; }

        private class VictimEntry
        {
            public IHyperdictionVictim victim;
            public HyperdictionSequence sequence;
            public int seed;
            public Vector3D DropPos;
            public bool dropped;
        }

        private class CatchEvent
        {
            public HyperdictorBlock hyperdictor;
            public readonly List<VictimEntry> Entries = new List<VictimEntry>();
            public bool anyDropped;
        }

        private readonly List<HyperdictorBlock> Hyperdictors = new List<HyperdictorBlock>();
        private readonly Dictionary<long, HyperdictorBlock> HyperdictorsById = new Dictionary<long, HyperdictorBlock>();
        private readonly List<CatchEvent> Events = new List<CatchEvent>();
        private readonly List<IHyperdictionVictim> VictimBuffer = new List<IHyperdictionVictim>();
        private readonly List<HyperdictorBlock> ReadyBuffer = new List<HyperdictorBlock>();

        private Dictionary<long, Vector3D> LastVictimPos = new Dictionary<long, Vector3D>();
        private Dictionary<long, Vector3D> NextVictimPos = new Dictionary<long, Vector3D>();

        private int tick;

        private bool isAuthority { get { return NetAuthority.isAuthority; } }

        public HyperdictionSession()
        {
            instance = this;
        }

        public void Close()
        {
            Hyperdictors.Clear();
            HyperdictorsById.Clear();
            Events.Clear();
            LastVictimPos.Clear();
            NextVictimPos.Clear();
            HyperdictionRules.Close();
            HyperdictorFx.Unload();
            if (instance == this)
                instance = null;
        }

        public void RegisterHyperdictor(HyperdictorBlock hd)
        {
            if (hd == null || hd.block == null || Hyperdictors.Contains(hd))
                return;

            Hyperdictors.Add(hd);
            HyperdictorsById[hd.block.EntityId] = hd;
        }

        public void UnregisterHyperdictor(HyperdictorBlock hd)
        {
            if (hd == null)
                return;

            Hyperdictors.Remove(hd);
            if (hd.block != null)
                HyperdictorsById.Remove(hd.block.EntityId);
        }

        public HyperdictorBlock GetHyperdictorOnGrid(MyCubeGrid grid)
        {
            if (grid == null)
                return null;

            for (int i = 0; i < Hyperdictors.Count; i++)
            {
                if (Hyperdictors[i].mainGrid == grid)
                    return Hyperdictors[i];
            }
            return null;
        }

        public void HandleToggleMessage(HyperdictorToggleMessage msg, ulong sender)
        {
            if (msg == null || !MyAPIGateway.Multiplayer.IsServer)
                return;

            HyperdictorBlock hd;
            if (!HyperdictorsById.TryGetValue(msg.entityId, out hd) || hd.block == null)
                return;

            long identity = MyAPIGateway.Players.TryGetIdentityId(sender);
            if (identity == 0L || !hd.block.HasPlayerAccess(identity))
                return;

            hd.ApplySetting((HyperdictorSetting)msg.setting, msg.value, identity);
        }

        public void HandleSyncMessage(HyperdictorSyncMessage msg)
        {
            if (msg == null || MyAPIGateway.Multiplayer.IsServer)
                return;

            HyperdictorBlock hd;
            if (HyperdictorsById.TryGetValue(msg.entityId, out hd))
                hd.ApplyServerSync(msg);
        }

        public void HandleClientSequenceMessage(HyperdictionSequenceMessage msg)
        {
            if (msg == null || MyAPIGateway.Multiplayer.IsServer)
                return;

            if ((HyperdictionMessageKind)msg.kind == HyperdictionMessageKind.fire)
            {
                HyperdictorBlock hd;
                if (HyperdictorsById.TryGetValue(msg.hyperdictorBlockEntityId, out hd))
                    hd.PlayFireEffect();
                return;
            }

            IHyperdictionVictim victim = FindVictim(msg.victimGridEntityId);
            if (victim == null)
                return;

            switch ((HyperdictionMessageKind)msg.kind)
            {
                case HyperdictionMessageKind.start:
                    if (victim.hyperdiction == null)
                        victim.BeginHyperdiction(msg.randomSeed, msg.DropPosition);
                    break;
                case HyperdictionMessageKind.abort:
                    if (victim.hyperdiction != null)
                        victim.AbortHyperdiction();
                    break;
                case HyperdictionMessageKind.drop:
                    if (victim.hyperdiction != null)
                    {
                        victim.HyperdictionDrop();
                        HyperdictorFx.Knockout(victim);
                    }
                    break;
            }
        }

        private void Broadcast(HyperdictionMessageKind kind, long gridId, long hyperdictorBlockId, int seed, Vector3D position)
        {
            if (!MyAPIGateway.Multiplayer.IsServer)
                return;

            var msg = new HyperdictionSequenceMessage
            {
                kind = (int)kind,
                victimGridEntityId = gridId,
                hyperdictorBlockEntityId = hyperdictorBlockId,
                randomSeed = seed,
                DropPosition = position
            };

            byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
            MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.hyperdictionSequencePacket, data);
        }

        private static IHyperdictionVictim FindVictim(long gridId)
        {
            var session = WarpDriveSession.instance;
            if (session == null || gridId == 0L)
                return null;

            IHyperdictionVictim victim = session.GetGridHyperspace(gridId);
            if (victim == null)
                victim = session.GetGridCapitalFSD(gridId);
            return victim;
        }

        public void UpdateSimulation()
        {
            HyperdictorFx.Update();

            if (!isAuthority)
                return;

            tick++;

            if (Events.Count > 0)
                MonitorEvents();

            CheckFields();
        }

        private void CollectVictims()
        {
            VictimBuffer.Clear();

            var session = WarpDriveSession.instance;
            if (session == null)
                return;

            foreach (var hs in session.HyperspaceSystems)
            {
                if (hs != null && hs.canBeHyperdicted)
                    VictimBuffer.Add(hs);
            }

            foreach (var cap in session.CapitalFSDSystems)
            {
                if (cap != null && cap.canBeHyperdicted)
                    VictimBuffer.Add(cap);
            }
        }

        private static bool GroupContains(GridSystem gridSystem, MyCubeGrid grid)
        {
            if (gridSystem == null || grid == null)
                return false;

            foreach (var g in gridSystem.gridGroup)
            {
                if (g == grid)
                    return true;
            }
            return false;
        }

        private static Vector3D GridCenter(MyCubeGrid grid)
        {
            return Vector3D.Transform((Vector3D)grid.PositionComp.LocalAABB.Center, grid.WorldMatrix);
        }

        private bool IsHeld(IHyperdictionVictim victim)
        {
            for (int i = 0; i < Events.Count; i++)
            {
                foreach (var entry in Events[i].Entries)
                {
                    if (entry.victim == victim)
                        return true;
                }
            }
            return false;
        }

        public static bool IsFriendly(HyperdictorBlock hd, MyCubeGrid victimGrid)
        {
            var owners = victimGrid.BigOwners;
            if (owners == null || hd.block == null)
                return false;

            for (int i = 0; i < owners.Count; i++)
            {
                var relation = hd.block.GetUserRelationToOwner(owners[i]);
                if (relation == MyRelationsBetweenPlayerAndBlock.Owner || relation == MyRelationsBetweenPlayerAndBlock.FactionShare)
                    return true;
            }
            return false;
        }

        public bool IsInsideEnemyField(MyCubeGrid grid)
        {
            if (grid == null)
                return false;

            Vector3D pos = grid.PositionComp.GetPosition();
            for (int i = 0; i < Hyperdictors.Count; i++)
            {
                HyperdictorBlock hd = Hyperdictors[i];
                MyCubeGrid hdGrid = hd.mainGrid;
                if (!hd.isReady || hd.block == null || hd.block.MarkedForClose || !hd.block.IsFunctional || hdGrid == null)
                    continue;
                if (hdGrid == grid || MyAPIGateway.GridGroups.HasConnection(hdGrid, grid, GridLinkTypeEnum.Physical))
                    continue;
                if (Vector3D.DistanceSquared(hdGrid.PositionComp.GetPosition(), pos) > hd.fieldRadiusMeters * hd.fieldRadiusMeters)
                    continue;
                if (IsFriendly(hd, grid))
                    continue;
                return true;
            }
            return false;
        }

        public bool IsCatching(HyperdictorBlock hd)
        {
            for (int i = 0; i < Events.Count; i++)
            {
                if (Events[i].hyperdictor == hd)
                    return true;
            }
            return false;
        }

        private void CheckFields()
        {
            ReadyBuffer.Clear();
            for (int h = 0; h < Hyperdictors.Count; h++)
            {
                HyperdictorBlock hd = Hyperdictors[h];
                if (hd.canFire && hd.mainGrid != null)
                    ReadyBuffer.Add(hd);
            }

            if (ReadyBuffer.Count == 0)
            {
                LastVictimPos.Clear();
                return;
            }

            CollectVictims();
            NextVictimPos.Clear();

            for (int i = 0; i < VictimBuffer.Count; i++)
            {
                IHyperdictionVictim victim = VictimBuffer[i];
                MyCubeGrid grid = victim.hyperdictionGrid;
                if (grid == null || grid.MarkedForClose)
                    continue;

                Vector3D cur = GridCenter(grid);
                Vector3D prev;
                if (!LastVictimPos.TryGetValue(grid.EntityId, out prev))
                    prev = cur;
                NextVictimPos[grid.EntityId] = cur;

                if (IsHeld(victim))
                    continue;

                for (int h = 0; h < ReadyBuffer.Count; h++)
                {
                    HyperdictorBlock hd = ReadyBuffer[h];
                    if (hd.isBusy || GroupContains(victim.gridSystem, hd.mainGrid))
                        continue;

                    Vector3D hdPos = GridCenter(hd.mainGrid);
                    Vector3D entry;
                    if (!HyperdictionSequence.SegmentSphereEntry(prev, cur, hdPos, hd.fieldRadiusMeters, out entry))
                        continue;

                    if (IsFriendly(hd, grid))
                        continue;

                    if (TryCatch(hd, victim))
                        break;
                }
            }

            var swap = LastVictimPos;
            LastVictimPos = NextVictimPos;
            NextVictimPos = swap;

            if (tick % 30 == 0)
            {
                for (int h = 0; h < ReadyBuffer.Count; h++)
                {
                    HyperdictorBlock hd = ReadyBuffer[h];
                    if (hd.canFire && FindChargedJumpDrives(hd, true))
                        Fire(hd);
                }
            }
        }

        // The shot: its charge is spent, the EMP blast goes off and every charged vanilla jump drive on an enemy ship in the field
        // is damaged below functional.
        private void Fire(HyperdictorBlock hd)
        {
            hd.SpendShot();
            hd.PlayFireEffect();
            Broadcast(HyperdictionMessageKind.fire, 0L, hd.block.EntityId, 0, hd.block.GetPosition());

            FindChargedJumpDrives(hd, false);
            for (int i = 0; i < JumpDriveBuffer.Count; i++)
                DisableJumpDrive(hd, JumpDriveBuffer[i]);
            JumpDriveBuffer.Clear();
        }

        private readonly List<IMyEntity> EntityBuffer = new List<IMyEntity>();
        private readonly List<IMyJumpDrive> JumpDriveBuffer = new List<IMyJumpDrive>();

        // Fills JumpDriveBuffer with the charged vanilla jump drives on enemy ships (not stations) inside the field;
        // with firstOnly it stops at the first one found.
        private bool FindChargedJumpDrives(HyperdictorBlock hd, bool firstOnly)
        {
            JumpDriveBuffer.Clear();
            MyCubeGrid hdGrid = hd.mainGrid;
            if (hdGrid == null)
                return false;

            var sphere = new BoundingSphereD(hd.block.GetPosition(), hd.fieldRadiusMeters);
            EntityBuffer.Clear();
            EntityBuffer.AddRange(MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere));

            for (int e = 0; e < EntityBuffer.Count; e++)
            {
                var grid = EntityBuffer[e] as MyCubeGrid;
                if (grid == null || grid.MarkedForClose || grid.Physics == null || grid.IsStatic || grid == hdGrid)
                    continue;
                if (MyAPIGateway.GridGroups.HasConnection(hdGrid, grid, GridLinkTypeEnum.Physical) || IsFriendly(hd, grid))
                    continue;

                foreach (var fat in grid.GetFatBlocks())
                {
                    var jd = fat as IMyJumpDrive;
                    if (jd == null || !jd.IsFunctional || jd.MaxStoredPower <= 0f || jd.CurrentStoredPower < jd.MaxStoredPower * 0.999f)
                        continue;
                    if (Vector3D.DistanceSquared(jd.GetPosition(), sphere.Center) > sphere.Radius * sphere.Radius)
                        continue;

                    JumpDriveBuffer.Add(jd);
                    if (firstOnly)
                    {
                        EntityBuffer.Clear();
                        return true;
                    }
                }
            }

            EntityBuffer.Clear();
            return JumpDriveBuffer.Count > 0;
        }

        private static void DisableJumpDrive(HyperdictorBlock hd, IMyJumpDrive jd)
        {
            var slim = jd.SlimBlock;
            var def = slim?.BlockDefinition as MyCubeBlockDefinition;
            if (slim == null || def == null)
                return;

            for (int k = 0; k < 4 && jd.IsFunctional && !jd.MarkedForClose; k++)
            {
                float damage = Math.Max(slim.Integrity - slim.MaxIntegrity * def.CriticalIntegrityRatio, 0f) + slim.MaxIntegrity * 0.01f;
                slim.DoDamage(damage, MyDamageType.Explosion, true, null, hd.block.EntityId);
            }

            HudEvents.Post(jd.CubeGrid.EntityId, 0L, "JUMP DRIVE DISABLED - HYPERDICTION FIELD", HudSeverity.Critical, HudRoute.Server, 5f);
        }

        private bool TryCatch(HyperdictorBlock hd, IHyperdictionVictim victim)
        {
            MyCubeGrid victimGrid = victim.hyperdictionGrid;
            MyCubeGrid hdGrid = hd.mainGrid;
            Vector3D hdPos = GridCenter(hdGrid);
            Vector3D victimPos = GridCenter(victimGrid);

            var ignore = new HashSet<IMyCubeGrid>();
            foreach (var g in victim.gridSystem.gridGroup) ignore.Add(g);
            var hdGroup = new List<IMyCubeGrid>();
            MyAPIGateway.GridGroups.GetGroup(hdGrid, GridLinkTypeEnum.Physical, hdGroup);
            foreach (var g in hdGroup) ignore.Add(g);

            int seed = WarpDriveSession.instance.rand.Next(1, 100000);
            Vector3D drop = HyperdictionSequence.ComputeDropNear(hdPos, victimPos - hdPos, seed,
                victimGrid.PositionComp.WorldVolume.Radius, hdGrid.PositionComp.WorldVolume.Radius, ignore);

            if (!StartCatch(hd, victim, drop, seed))
                return false;

            Fire(hd);
            return true;
        }

        private bool StartCatch(HyperdictorBlock hd, IHyperdictionVictim primary, Vector3D dropPos, int baseSeed)
        {
            MyCubeGrid primaryGrid = primary.hyperdictionGrid;
            Vector3D primaryCenter = GridCenter(primaryGrid);

            var victims = new List<IHyperdictionVictim> { primary };
            var lobby = FleetJumpSystem.GetLobbyForGrid(primaryGrid.EntityId);
            if (lobby != null)
            {
                foreach (long memberId in lobby.InTransitGridIds)
                {
                    if (memberId == primaryGrid.EntityId)
                        continue;

                    IHyperdictionVictim member = FindVictim(memberId);
                    if (member != null && member.canBeHyperdicted && !IsHeld(member) && !GroupContains(member.gridSystem, hd.mainGrid))
                        victims.Add(member);
                }
            }

            var ev = new CatchEvent { hyperdictor = hd };

            for (int i = 0; i < victims.Count; i++)
            {
                IHyperdictionVictim v = victims[i];
                Vector3D drop = dropPos;
                if (i > 0)
                {
                    Vector3D offset = GridCenter(v.hyperdictionGrid) - primaryCenter;
                    double len = offset.Length();
                    if (len > 1000.0)
                        offset *= 1000.0 / len;
                    drop = dropPos + offset;
                }

                int seed = baseSeed + i * 7919;
                if (!v.BeginHyperdiction(seed, drop))
                    continue;

                ev.Entries.Add(new VictimEntry { victim = v, sequence = v.hyperdiction, seed = seed, DropPos = drop });
                Broadcast(HyperdictionMessageKind.start, v.hyperdictionGrid.EntityId, hd.block.EntityId, seed, drop);
            }

            if (ev.Entries.Count == 0)
                return false;

            hd.isBusy = true;
            Events.Add(ev);
            return true;
        }

        private void MonitorEvents()
        {
            for (int e = Events.Count - 1; e >= 0; e--)
            {
                CatchEvent ev = Events[e];
                HyperdictorBlock hd = ev.hyperdictor;
                bool hdOk = hd != null && hd.block != null && !hd.block.MarkedForClose && hd.block.IsFunctional && hd.block.Enabled;

                for (int i = ev.Entries.Count - 1; i >= 0; i--)
                {
                    VictimEntry entry = ev.Entries[i];
                    IHyperdictionVictim v = entry.victim;
                    MyCubeGrid grid = v.hyperdictionGrid;

                    if (entry.dropped || grid == null || grid.MarkedForClose || v.hyperdiction != entry.sequence)
                    {
                        ev.Entries.RemoveAt(i);
                        continue;
                    }

                    if (!hdOk && !entry.sequence.isRecovering)
                    {
                        v.AbortHyperdiction();
                        Broadcast(HyperdictionMessageKind.abort, grid.EntityId, hd != null && hd.block != null ? hd.block.EntityId : 0L, entry.seed, entry.DropPos);
                    }
                }

                if (ev.Entries.Count == 0)
                {
                    FinishEvent(ev);
                    Events.RemoveAt(e);
                }
            }
        }

        private void FinishEvent(CatchEvent ev)
        {
            HyperdictorBlock hd = ev.hyperdictor;
            if (hd == null)
                return;

            hd.isBusy = false;
            if (ev.anyDropped && hd.block != null && !hd.block.MarkedForClose)
                hd.OnVictimDropped();
        }

        public void OnSequenceComplete(IHyperdictionVictim victim)
        {
            if (!isAuthority || victim == null || victim.hyperdictionGrid == null)
                return;

            long gridId = victim.hyperdictionGrid.EntityId;
            foreach (var ev in Events)
            {
                foreach (var entry in ev.Entries)
                {
                    if (entry.victim != victim)
                        continue;

                    if (entry.dropped)
                        return;

                    entry.dropped = true;
                    ev.anyDropped = true;
                    victim.HyperdictionDrop();
                    HyperdictorFx.Knockout(victim);
                    Broadcast(HyperdictionMessageKind.drop, gridId, ev.hyperdictor.block.EntityId, entry.seed, entry.DropPos);

                    return;
                }
            }

            victim.HyperdictionDrop();
            HyperdictorFx.Knockout(victim);
        }
    }

    public class HyperdictionSequence
    {
        public const int totalTicks = 540;
        public const int recoveryTicks = 120;
        public const float referenceMassKg = 1807008f;

        public int seed { get; private set; }
        public float scale { get; private set; }
        public Vector3D CatchPos { get; private set; }
        public Vector3D ControlPos { get; private set; }
        public Vector3D DropPos { get; private set; }
        public MatrixD CatchOrientation { get; private set; }
        public Vector3D CatchDirection { get; private set; }
        public Vector3D LocalCenter { get; private set; }

        public int elapsedTicks;
        public int recoverStartTick = -1;

        public bool isRecovering { get { return recoverStartTick >= 0; } }
        public bool recoveryComplete { get { return isRecovering && elapsedTicks - recoverStartTick >= recoveryTicks; } }

        public HyperdictionSequence(int seed, float massKg,
            Vector3D catchPos, Vector3D dropPos, MatrixD catchOrientation, Vector3D catchDirection, Vector3D localCenter)
        {
            this.seed = seed;
            scale = ScaleForMass(massKg);
            this.CatchPos = catchPos;
            this.DropPos = dropPos;
            catchOrientation.Translation = Vector3D.Zero;
            this.CatchOrientation = catchOrientation;
            this.LocalCenter = localCenter;
            this.CatchDirection = catchDirection.LengthSquared() > 0.001 ? Vector3D.Normalize(catchDirection) : (Vector3D)catchOrientation.Forward;

            double d = Vector3D.Distance(catchPos, dropPos);
            ControlPos = catchPos + this.CatchDirection * (d * 0.5);

            BuildKeyFrames();
        }

        public static float ScaleForMass(float massKg)
        {
            if (massKg <= referenceMassKg) return 1.0f;
            return Math.Max(0.25f, (float)Math.Sqrt(referenceMassKg / massKg));
        }

        public static float MassOf(MyCubeGrid grid)
        {
            if (grid == null) return 0f;
            float baseMass, physicalMass;
            return grid.GetCurrentMass(out baseMass, out physicalMass, GridLinkTypeEnum.Physical);
        }

        private readonly float[] SimYaw = new float[totalTicks + 1];
        private readonly float[] SimPitch = new float[totalTicks + 1];
        private readonly float[] SimRoll = new float[totalTicks + 1];

        private struct Kick
        {
            public int tick;
            public float yaw, pitch, roll;
            public float weight;
            public int duration;
        }

        private readonly List<Kick> Kicks = new List<Kick>();

        private static float Smooth(float x)
        {
            x = MathHelper.Clamp(x, 0f, 1f);
            return x * x * (3f - 2f * x);
        }

        private const float rumbleFloor = 1.25f;

        private static float Envelope(int tick)
        {
            if (tick < 130) return 1.0f + 0.25f * Smooth(tick / 130f);
            if (tick < 242) return 1.25f + 0.25f * Smooth((tick - 130f) / 50f);
            if (tick < 300) return 1.5f - (1.5f - rumbleFloor) * Smooth((tick - 242) / 58f);
            if (tick < 380) return rumbleFloor;
            return rumbleFloor + (1.5f - rumbleFloor) * Smooth((tick - 380) / (totalTicks - 380f));
        }

        private float KickProximity(int tick)
        {
            float p = 0f;
            for (int i = 0; i < Kicks.Count; i++)
            {
                float d = tick - Kicks[i].tick;
                float w = 0.5f + 0.5f * Kicks[i].weight;
                p += w * (float)Math.Exp(d < 0 ? d / 6.0 : -d / 16.0);
            }
            return Math.Min(p, 1f);
        }

        private void BuildKeyFrames()
        {
            var rng = new Random(seed);
            float s = scale;
            float vary = 0.85f + 0.3f * (float)rng.NextDouble();
            float side = rng.Next(2) == 0 ? 1f : -1f;

            int t1 = 150 + rng.Next(-5, 6);
            Kicks.Add(new Kick { tick = t1, yaw = 1.1f * vary * side, pitch = 0.5f * vary, roll = 1.6f * side, weight = 0.6f, duration = 16 });
            int t2 = 228 + rng.Next(-4, 5);
            Kicks.Add(new Kick { tick = t2, yaw = -1.3f * vary * side, pitch = -0.7f * vary, roll = -2.3f * side, weight = 1.0f, duration = 18 });

            int t = 262 + rng.Next(0, 25);
            while (t < 400)
            {
                float m = 0.25f + 0.25f * (float)rng.NextDouble();
                float sg = rng.Next(2) == 0 ? 1f : -1f;
                Kicks.Add(new Kick { tick = t, yaw = sg * 0.8f * m * (float)(rng.NextDouble() - 0.3), pitch = 0.6f * m * ((float)rng.NextDouble() - 0.5f), roll = sg * 1.5f * m, weight = 0.2f, duration = 22 });
                t += 40 + rng.Next(0, 36);
            }

            float sign = rng.Next(2) == 0 ? 1f : -1f;
            for (int i = 0; i < 4; i++)
            {
                int tick = 414 + 30 * i + rng.Next(-6, 7);
                float mag = 1.5f + 0.8f * (float)rng.NextDouble();
                Kicks.Add(new Kick { tick = tick, yaw = ((float)rng.NextDouble() - 0.5f) * 0.9f, pitch = ((float)rng.NextDouble() - 0.5f) * 0.7f, roll = sign * mag, weight = 0.5f, duration = 12 });
                if (rng.NextDouble() < 0.6)
                    Kicks.Add(new Kick { tick = tick + 12 + rng.Next(0, 8), yaw = ((float)rng.NextDouble() - 0.5f) * 0.5f, pitch = ((float)rng.NextDouble() - 0.5f) * 0.5f, roll = -sign * (0.4f + 0.4f * (float)rng.NextDouble()), weight = 0.2f, duration = 12 });
                sign = -sign;
            }
            Kicks.Sort((a, b) => a.tick.CompareTo(b.tick));

            var swayFreq = new float[3, 3];
            var swayPhase = new float[3, 3];
            var buzzFreq = new float[3, 2];
            var buzzPhase = new float[3, 2];
            for (int a = 0; a < 3; a++)
            {
                for (int j = 0; j < 3; j++)
                {
                    swayFreq[a, j] = (3f + 1.8f * j) * (0.8f + 0.4f * (float)rng.NextDouble());
                    swayPhase[a, j] = (float)(rng.NextDouble() * Math.PI * 2.0);
                }
                for (int j = 0; j < 2; j++)
                {
                    buzzFreq[a, j] = (j == 0 ? 33f : 57f) * (0.8f + 0.4f * (float)rng.NextDouble());
                    buzzPhase[a, j] = (float)(rng.NextDouble() * Math.PI * 2.0);
                }
            }

            float[] k = { 12f, 14f, 9f };
            float[] zeta = { 0.30f, 0.30f, 0.27f };
            float[] lim = { 0.40f * s, 0.25f * s, 0.60f * s };
            float[] swayAmp = { 2f, 1.6f, 2.4f };
            float[] th = new float[3];
            float[] om = new float[3];
            float[] o = new float[3];

            const int sub = 4;
            float dt = 1f / 60f / sub;
            int nextKick = 0;
            var active = new List<Kick>();

            for (int tick = 0; tick <= totalTicks; tick++)
            {
                float time = tick / 60f;
                float env = MathHelper.Clamp((Envelope(tick) - 1f) / 0.5f + 0.4f * KickProximity(tick), 0f, 1f);

                while (nextKick < Kicks.Count && Kicks[nextKick].tick <= tick)
                    active.Add(Kicks[nextKick++]);

                for (int q = active.Count - 1; q >= 0; q--)
                {
                    var kk = active[q];
                    int i = tick - kk.tick;
                    float f = Smooth((i + 1f) / kk.duration) - Smooth(i / (float)kk.duration);
                    om[0] += kk.yaw * s * f; om[1] += kk.pitch * s * f; om[2] += kk.roll * s * f;
                    if (i + 1 >= kk.duration) active.RemoveAt(q);
                }

                float swayEnv = env * Smooth((tick - 140f) / 50f);

                float dampMul = tick > 236 && tick < 330 ? 1.2f : 1f;

                for (int n = 0; n < sub; n++)
                {
                    for (int a = 0; a < 3; a++)
                    {
                        float torque = 0f;
                        for (int j = 0; j < 3; j++)
                            torque += (float)Math.Sin(swayFreq[a, j] * time + swayPhase[a, j]) * (j == 0 ? 0.6f : j == 1 ? 0.45f : 0.3f);
                        torque *= swayAmp[a] * swayEnv * s;

                        float acc = torque - k[a] * th[a] - 2f * zeta[a] * dampMul * (float)Math.Sqrt(k[a]) * om[a];

                        float over = Math.Abs(th[a]) - lim[a];
                        if (over > 0f)
                            acc -= Math.Sign(th[a]) * k[a] * 10f * over;

                        om[a] += acc * dt;
                        th[a] += om[a] * dt;
                    }
                }

                float buzz = 0.020f * env * s;
                for (int a = 0; a < 3; a++)
                {
                    float b = (float)(Math.Sin(buzzFreq[a, 0] * time + buzzPhase[a, 0]) * 0.6 + Math.Sin(buzzFreq[a, 1] * time + buzzPhase[a, 1]) * 0.4);
                    o[a] = th[a] + buzz * b * (a == 2 ? 1.8f : 1f);
                }
                SimYaw[tick] = o[0]; SimPitch[tick] = o[1]; SimRoll[tick] = o[2];
            }
        }

        private void Offsets(int tick, out float yaw, out float pitch, out float roll)
        {
            int i = MathHelper.Clamp(tick, 0, totalTicks);
            yaw = SimYaw[i]; pitch = SimPitch[i]; roll = SimRoll[i];
        }

        public float ShakeAt(int tick)
        {
            float v = Envelope(tick);

            for (int i = 0; i < Kicks.Count; i++)
            {
                if (tick < Kicks[i].tick) break;
                v += 0.45f * Kicks[i].weight * (float)Math.Exp(-(tick - Kicks[i].tick) / 12.0);
            }
            v = Math.Min(v, 1.6f);

            if (isRecovering)
            {
                float rt = MathHelper.Clamp((elapsedTicks - recoverStartTick) / (float)recoveryTicks, 0f, 1f);
                v = MathHelper.Lerp(v, 1.0f, rt);
            }

            return 1.0f + (v - 1.0f) * scale;
        }

        public MatrixD OffsetRotation(int tick)
        {
            int evalTick = isRecovering ? Math.Min(tick, recoverStartTick) : tick;
            float yaw, pitch, roll;
            Offsets(evalTick, out yaw, out pitch, out roll);

            if (isRecovering)
            {
                float rt = MathHelper.Clamp((tick - recoverStartTick) / (float)recoveryTicks, 0f, 1f);
                float k = 1f - rt * rt * (3f - 2f * rt);
                yaw *= k; pitch *= k; roll *= k;
            }

            return MatrixD.CreateFromYawPitchRoll(yaw, pitch, roll);
        }

        public MatrixD ApplyOffsets(MatrixD baseMatrix, int tick)
        {
            MatrixD baseRot = baseMatrix;
            baseRot.Translation = Vector3D.Zero;
            Vector3D center = baseMatrix.Translation + Vector3D.TransformNormal(LocalCenter, baseRot);

            MatrixD rot = OffsetRotation(tick) * baseRot;
            rot.Translation = center - Vector3D.TransformNormal(LocalCenter, rot);
            return rot;
        }

        public void PathAt(int tick, out Vector3D center, out Vector3D tangent)
        {
            double e = MathHelper.Clamp(tick / (double)totalTicks, 0f, 1f);

            double a = (1.0 - e) * (1.0 - e), b = 2.0 * (1.0 - e) * e, c = e * e;
            center = CatchPos * a + ControlPos * b + DropPos * c;

            Vector3D deriv = 2.0 * (1.0 - e) * (ControlPos - CatchPos) + 2.0 * e * (DropPos - ControlPos);
            tangent = deriv.LengthSquared() > 1e-6 ? Vector3D.Normalize(deriv) : CatchDirection;
        }

        public MatrixD BaseRotationFor(Vector3D tangent)
        {
            MatrixD baseRot = CatchOrientation;
            Vector3D axis = Vector3D.Cross(CatchDirection, tangent);
            double axisLen = axis.Length();
            if (axisLen > 1e-6)
            {
                double angle = Math.Atan2(axisLen, Vector3D.Dot(CatchDirection, tangent));
                baseRot = CatchOrientation * MatrixD.CreateFromAxisAngle(axis / axisLen, angle);
            }
            baseRot.Translation = Vector3D.Zero;
            return baseRot;
        }

        public MatrixD EvaluatePose(int tick, out Vector3D centerWorld)
        {
            Vector3D tangent;
            PathAt(tick, out centerWorld, out tangent);

            MatrixD rot = OffsetRotation(tick) * BaseRotationFor(tangent);
            rot.Translation = Vector3D.Zero;

            MatrixD pose = rot;
            pose.Translation = centerWorld - Vector3D.TransformNormal(LocalCenter, rot);
            return pose;
        }

        public static bool SegmentSphereEntry(Vector3D prev, Vector3D cur, Vector3D center, double radius, out Vector3D entry)
        {
            entry = prev;
            Vector3D d = cur - prev;
            Vector3D f = prev - center;
            double r2 = radius * radius;

            if (f.LengthSquared() <= r2)
                return true;

            double a = d.LengthSquared();
            if (a < 1e-9) return false;

            double b = 2.0 * Vector3D.Dot(f, d);
            double c = f.LengthSquared() - r2;
            double disc = b * b - 4.0 * a * c;
            if (disc < 0.0) return false;

            double sq = Math.Sqrt(disc);
            double t = (-b - sq) / (2.0 * a);
            if (t < 0.0 || t > 1.0) return false;

            entry = prev + d * t;
            return true;
        }

        public static Vector3D ComputeDropNear(Vector3D anchor, Vector3D towardVictim, int seed, double victimRadius, double anchorRadius, ICollection<IMyCubeGrid> ignoreGrids)
        {
            Vector3D dir = towardVictim.LengthSquared() > 1.0 ? Vector3D.Normalize(towardVictim) : Vector3D.Forward;
            Vector3D perp1 = Vector3D.CalculatePerpendicularVector(dir);
            Vector3D perp2 = Vector3D.Cross(dir, perp1);
            double dist = 1000.0 + victimRadius + anchorRadius;

            var rng = new Random(seed ^ 0x5bd1e995);
            Vector3D best = anchor + dir * dist;

            for (int attempt = 0; attempt < 10; attempt++)
            {
                double theta = attempt == 0 ? 0.0 : MathHelper.ToRadians(90.0) * Math.Sqrt(rng.NextDouble());
                double phi = rng.NextDouble() * Math.PI * 2.0;
                Vector3D lateral = perp1 * Math.Cos(phi) + perp2 * Math.Sin(phi);
                Vector3D candidate = anchor + Vector3D.Normalize(dir * Math.Cos(theta) + lateral * Math.Sin(theta)) * dist;

                if (HyperspaceSystem.InGravityWell(candidate))
                    continue;

                if (!IsAreaClear(candidate, victimRadius + 100.0, null, null, ignoreGrids))
                    continue;

                return ClampPlanetClearance(candidate, victimRadius);
            }

            return ClampPlanetClearance(best, victimRadius);
        }

        private static Vector3D ClampPlanetClearance(Vector3D result, double victimRadius)
        {
            var box = new BoundingBoxD(result - new Vector3D(100000), result + new Vector3D(100000));
            var planet = MyGamePruningStructure.GetClosestPlanet(ref box);
            if (planet != null)
            {
                Vector3D pCenter = planet.PositionComp.GetPosition();
                Vector3D pSurf = planet.GetClosestSurfacePointGlobal(ref result);
                double minSafeAlt = 500.0 + victimRadius;
                double alt = (result - pCenter).Length() - (pSurf - pCenter).Length();
                if (alt < minSafeAlt)
                    result = pSurf + Vector3D.Normalize(pSurf - pCenter) * minSafeAlt;
            }
            return result;
        }

        private static bool IsAreaClear(Vector3D pos, double radius, MyCubeGrid hdGrid, MyCubeGrid victimGrid, ICollection<IMyCubeGrid> ignoreGrids)
        {
            var sphere = new BoundingSphereD(pos, radius);
            List<IMyEntity> ents = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere);
            if (ents == null) return true;

            foreach (var ent in ents)
            {
                var grid = ent as MyCubeGrid;
                if (grid != null)
                {
                    if (grid == victimGrid) continue;
                    if (ignoreGrids != null && ignoreGrids.Contains(grid)) continue;
                    return false;
                }

                if (ent is MyVoxelBase && !(ent is MyPlanet))
                    return false;
            }

            return true;
        }
    }

    public static class HyperdictorControls
    {
        private static bool controlsInitialized = false;
        private static readonly string[] FieldNames = { "Low (120km)", "High (250km)" };

        public static void RegisterControls()
        {
            if (controlsInitialized || MyAPIGateway.Utilities.IsDedicated)
                return;

            controlsInitialized = true;

            var separator = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSeparator, IMyUpgradeModule>("HyperdictorSeparator");
            separator.Enabled = IsHyperdictor;
            separator.Visible = IsHyperdictor;
            MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(separator);

            var activeSwitch = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlOnOffSwitch, IMyUpgradeModule>("HyperdictorActive");
            activeSwitch.Title = MyStringId.GetOrCompute("Hyperdictor Active");
            activeSwitch.Tooltip = MyStringId.GetOrCompute("Activates the Hyperdictor. It starts up for 10 seconds before it can fire and draws 10 MW while active.");
            activeSwitch.OnText = MyStringId.GetOrCompute("On");
            activeSwitch.OffText = MyStringId.GetOrCompute("Off");
            activeSwitch.Enabled = IsHyperdictor;
            activeSwitch.Visible = IsHyperdictor;
            activeSwitch.Getter = (b) => { var hd = GetHyperdictor(b); return hd != null && hd.activeOn; };
            activeSwitch.Setter = (b, v) => Send(b, HyperdictorSetting.active, v ? 1 : 0);
            MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(activeSwitch);

            var fieldBox = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlCombobox, IMyUpgradeModule>("HyperdictorField");
            fieldBox.Title = MyStringId.GetOrCompute("Field Power");
            fieldBox.Tooltip = MyStringId.GetOrCompute("Low: 120km radius, 50 MWh per shot. High: 250km radius, 150 MWh per shot.");
            fieldBox.Enabled = IsHyperdictor;
            fieldBox.Visible = IsHyperdictor;
            fieldBox.ComboBoxContent = (list) =>
            {
                for (int i = 0; i < FieldNames.Length; i++)
                    list.Add(new MyTerminalControlComboBoxItem { Key = i, Value = MyStringId.GetOrCompute(FieldNames[i]) });
            };
            fieldBox.Getter = (b) => { var hd = GetHyperdictor(b); return hd != null && hd.highField ? 1 : 0; };
            fieldBox.Setter = (b, v) => Send(b, HyperdictorSetting.highField, (int)v);
            MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(fieldBox);

            var chargeSwitch = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlOnOffSwitch, IMyUpgradeModule>("HyperdictorCharging");
            chargeSwitch.Title = MyStringId.GetOrCompute("Hyperdictor Charging");
            chargeSwitch.Tooltip = MyStringId.GetOrCompute("Turns charging of the Hyperdictor's store on or off. Stored charge is kept while off.");
            chargeSwitch.OnText = MyStringId.GetOrCompute("On");
            chargeSwitch.OffText = MyStringId.GetOrCompute("Off");
            chargeSwitch.Enabled = IsHyperdictor;
            chargeSwitch.Visible = IsHyperdictor;
            chargeSwitch.Getter = (b) => { var hd = GetHyperdictor(b); return hd == null || hd.chargingEnabled; };
            chargeSwitch.Setter = (b, v) => Send(b, HyperdictorSetting.charging, v ? 1 : 0);
            MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(chargeSwitch);

            var modeBox = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlCombobox, IMyUpgradeModule>("HyperdictorChargeMode");
            modeBox.Title = MyStringId.GetOrCompute("Charge Mode");
            modeBox.Tooltip = MyStringId.GetOrCompute("How fast the Hyperdictor's store fills from empty: Low 40 min, Medium 20 min, High 10 min. Faster modes draw more power while charging.");
            modeBox.Enabled = IsHyperdictor;
            modeBox.Visible = IsHyperdictor;
            modeBox.ComboBoxContent = (list) =>
            {
                for (int i = 0; i < HyperdictorBlock.ChargeMinutes.Length; i++)
                    list.Add(new MyTerminalControlComboBoxItem { Key = i, Value = MyStringId.GetOrCompute(WarpDrive.ChargeModeNames[i] + " (" + HyperdictorBlock.ChargeMinutes[i].ToString("0") + " min)") });
            };
            modeBox.Getter = (b) => { var hd = GetHyperdictor(b); return hd != null ? hd.chargeMode : HyperdictorBlock.defaultChargeMode; };
            modeBox.Setter = (b, v) => Send(b, HyperdictorSetting.chargeMode, (int)v);
            MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(modeBox);

            AddAction("HyperdictorActiveToggle", "Hyperdictor Active On/Off", "Toggle", (b, hd) => Send(b, HyperdictorSetting.active, hd.activeOn ? 0 : 1), ActiveWriter);
            AddAction("HyperdictorActiveOn", "Hyperdictor Active On", "SwitchOn", (b, hd) => Send(b, HyperdictorSetting.active, 1), ActiveWriter);
            AddAction("HyperdictorActiveOff", "Hyperdictor Active Off", "SwitchOff", (b, hd) => Send(b, HyperdictorSetting.active, 0), ActiveWriter);
            AddAction("HyperdictorFieldToggle", "Hyperdictor Field Low/High", "Toggle", (b, hd) => Send(b, HyperdictorSetting.highField, hd.highField ? 0 : 1),
                (b, sb) => { var hd = GetHyperdictor(b); if (hd != null) sb.Append(hd.highField ? "High" : "Low"); });
            AddAction("HyperdictorChargingToggle", "Hyperdictor Charging On/Off", "Toggle", (b, hd) => Send(b, HyperdictorSetting.charging, hd.chargingEnabled ? 0 : 1), ChargingWriter);
            AddAction("HyperdictorChargingOn", "Hyperdictor Charging On", "SwitchOn", (b, hd) => Send(b, HyperdictorSetting.charging, 1), ChargingWriter);
            AddAction("HyperdictorChargingOff", "Hyperdictor Charging Off", "SwitchOff", (b, hd) => Send(b, HyperdictorSetting.charging, 0), ChargingWriter);
            AddAction("HyperdictorChargeModeNext", "Hyperdictor Next Charge Mode", "Increase", (b, hd) => Send(b, HyperdictorSetting.chargeMode, Math.Min(hd.chargeMode + 1, HyperdictorBlock.ChargeMinutes.Length - 1)), ChargeModeWriter);
            AddAction("HyperdictorChargeModePrev", "Hyperdictor Previous Charge Mode", "Decrease", (b, hd) => Send(b, HyperdictorSetting.chargeMode, Math.Max(hd.chargeMode - 1, 0)), ChargeModeWriter);

            var statusProp = MyAPIGateway.TerminalControls.CreateProperty<string, IMyUpgradeModule>("HyperdictorStatus");
            statusProp.Enabled = IsHyperdictor;
            statusProp.Visible = IsHyperdictor;
            statusProp.Getter = (b) => { var hd = GetHyperdictor(b); return hd != null ? HyperspaceControls.StatusName(hd.state) : "None"; };
            MyAPIGateway.TerminalControls.AddControl<IMyUpgradeModule>(statusProp);
        }

        private static void AddAction(string id, string name, string icon, Action<IMyTerminalBlock, HyperdictorBlock> act, Action<IMyTerminalBlock, StringBuilder> writer)
        {
            var action = MyAPIGateway.TerminalControls.CreateAction<IMyUpgradeModule>(id);
            action.Name = new StringBuilder(name);
            action.Icon = "Textures\\GUI\\Icons\\Actions\\" + icon + ".dds";
            action.Enabled = IsHyperdictor;
            action.Action = (b) => { var hd = GetHyperdictor(b); if (hd != null) act(b, hd); };
            action.Writer = writer;
            MyAPIGateway.TerminalControls.AddAction<IMyUpgradeModule>(action);
        }

        private static HyperdictorBlock GetHyperdictor(IMyTerminalBlock block)
        {
            return block?.GameLogic?.GetAs<HyperdictorBlock>();
        }

        private static bool IsHyperdictor(IMyTerminalBlock block)
        {
            return GetHyperdictor(block) != null;
        }

        private static void ActiveWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var hd = GetHyperdictor(block);
            if (hd == null)
                return;

            switch (hd.state)
            {
                case HyperdictorState.ready:
                    sb.Append(hd.isBusy ? "Firing" : "Ready");
                    break;
                case HyperdictorState.startingUp:
                    sb.Append("Start ").Append((hd.startupTicksLeft + 59) / 60).Append('s');
                    break;
                case HyperdictorState.notReady:
                    sb.Append("Blocked");
                    break;
                default:
                    sb.Append("Off ").Append((int)(hd.storedChargeRatio * 100)).Append('%');
                    break;
            }
        }

        private static void ChargingWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var hd = GetHyperdictor(block);
            if (hd != null)
                sb.Append(hd.chargingEnabled ? "On" : "Off");
        }

        private static void ChargeModeWriter(IMyTerminalBlock block, StringBuilder sb)
        {
            var hd = GetHyperdictor(block);
            if (hd != null)
                sb.Append(WarpDrive.ChargeModeNames[hd.chargeMode]);
        }

        private static void Send(IMyTerminalBlock block, HyperdictorSetting setting, int value)
        {
            var hd = GetHyperdictor(block);
            if (hd == null)
                return;

            long playerId = MyAPIGateway.Session?.Player?.IdentityId ?? 0L;

            if (MyAPIGateway.Multiplayer.IsServer)
            {
                hd.ApplySetting(setting, value, playerId);
                return;
            }

            hd.SetLocal(setting, value);
            var msg = new HyperdictorToggleMessage
            {
                entityId = block.EntityId,
                setting = (int)setting,
                value = value
            };

            byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
            MyAPIGateway.Multiplayer.SendMessageToServer(WarpDriveSession.hyperdictorTogglePacket, data);
        }
    }
}