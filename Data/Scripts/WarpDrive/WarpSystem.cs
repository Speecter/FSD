using Sandbox.Common.ObjectBuilders.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Character.Components;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using System;
using System.Collections.Generic;
using System.Linq;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.Game.ObjectBuilders.Components;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace WarpDriveMod
{
    public class WarpSystem : IMyOxygenProvider
    {
        public bool valid => grid != null && grid.valid;
        public int id { get; private set; }
        public State warpState { get; set; }
        public event Action<WarpSystem> OnSystemInvalidatedAction;
        public List<IMyPlayer> onlinePlayers = new List<IMyPlayer>();
        public double currentSpeedPt = Settings.GetShared().startSpeed;
        private float streakSpeedFraction;
        public double throttleRatio = 0.0;
        public int driveHeat { get; set; }
        public Vector3D? CruiseTargetCoords;
        public string cruiseTargetName = string.Empty;
        public float heatGenerationRate { get; private set; }
        public float heatDissipationRate { get; private set; }
        public float heatCapacity { get; private set; }
        public GridSystem grid;
        public bool isSleeping { get; private set; }
        public HyperspaceSystem hyperspace { get; private set; }
        public CapitalFSD capitalFSD { get; private set; }

        private MatrixD gridMatrix;
        public Vector3D CruiseDirection { get { return gridMatrix.Forward; } }
        private readonly Dictionary<IMyCubeGrid, HashSet<WarpDrive>> warpDrives = new Dictionary<IMyCubeGrid, HashSet<WarpDrive>>();
        private readonly List<IMyPlayer> playersInWarpList = new List<IMyPlayer>();
        private readonly Dictionary<long, float> playerOxygenSnapshot = new Dictionary<long, float>();
        private long pilotId;
        public IMyShipController controlSeat;
        private readonly Dictionary<IMyGyro, float> gyroBlocks = new Dictionary<IMyGyro, float>();
        private MyParticleEffect effect;
        private MyParticleEffect exitEffect;
        private int exitEffectTicks;
        private readonly MyEntity3DSoundEmitter sound;
        private readonly MyEntity3DSoundEmitter loopSound;
        private readonly MyEntity3DSoundEmitter spoolSound;
        private bool cruiseRampStarted;
        private bool spoolSoundStarted;
        private long startChargeRuntime;
        private long spoolFinishTick;
        private long spoolTotalTicks;
        private bool enemyInRange;
        private bool hasEnoughPower = true;
        private bool primaryFunctional;
        public WarpDrive primaryDrive { get; private set; }
        private float totalHeat = 0;
        private int cachedActiveSinks = 0;
        private int cachedActiveSmallSinks = 0;
        private int speedUpSendToServerTick = 0;
        private int speedDownSendToServerTick = 0;
        private int powerCheckTick = 0;
        private bool? wasInGravity = null;

        public bool isPrototech = false;
        public const float earthGravity = 9.806652f;

        private static readonly Dictionary<long, float> PlanetSurfaceGravCache = new Dictionary<long, float>();

        public static void Unload()
        {
            PlanetSurfaceGravCache.Clear();
        }

        public string warnPlanetIntHUD = "Planetary interference detected!";
        public string warnDamagedHUD = "FS Drive Offline or Damaged!";
        public string warnPowerHUD = "Not enough power!";
        public string emergencyStopHUD = "Emergency Stop!";
        public string warnIsStaticHUD = "Unable to move static grid!";
        public string warnOverheatHUD = "FS Drive overheated!";
        public string warnProximityHUD = "Can't Start FS Drive. Proximity Alert!";
        public string warnCharacterHUD = "Emergency Stop! Lifeform detected!";
        public string warnNotSeatedHUD = "Emergency Stop! Occupant not seated!";
        public string warnDriveInUseHUD = "Another seat is piloting this grid!";
        public string warnRestabilizingHUD = "FS Drive Restabilizing...";
        public string warnConnectionHUD = "Emergency Stop! Connection changes detected!";
        public string warnCoolingHUD = "Cannot start FS Drive. Another drive is still cooling!";
        public string warnJumpActiveHUD = "Hyperspace jump in progress!";

        private const float heatPerMWDivisorB = 50f;
        private const float heatPerMWDivisorAPlus = 75f;
        private const float heatPerMWDivisorS = 100f;
        private bool inAllowedGravity => Settings.instance.AllowInGravity && GridGravityNow() > 0;

        public WarpSystem(WarpDrive block)
        {
            if (block == null || block.block == null || block.block.CubeGrid == null)
                return;

            isPrototech = IsPrototech(block);
            GetPlayerList();

            id = WarpDriveSession.instance.rand.Next(int.MinValue, int.MaxValue);

            grid = new GridSystem((MyCubeGrid)block.block.CubeGrid);

            GridSystem.BlockCounter warpDriveCounter = new GridSystem.BlockCounter((b) => b?.GameLogic?.GetAs<WarpDrive>() != null);
            warpDriveCounter.OnBlockAdded += OnDriveAdded;
            warpDriveCounter.OnBlockRemoved += OnDriveRemoved;
            grid.AddCounter("WarpDrives", warpDriveCounter);

            GridSystem.BlockCounter seatCounter = new GridSystem.BlockCounter((b) => b is IMyCockpit || b is IMyCryoChamber);
            seatCounter.OnBlockAdded += (b) => { if (warpState == State.active) GetOnboardPlayers(); };
            grid.AddCounter("Seats", seatCounter);

            grid.OnSystemInvalidated += OnSystemInvalidated;

            if (!MyAPIGateway.Utilities.IsDedicated && grid.mainGrid != null)
            {
                sound = new MyEntity3DSoundEmitter(grid.mainGrid)
                {
                    CanPlayLoopSounds = true
                };
                loopSound = new MyEntity3DSoundEmitter(grid.mainGrid)
                {
                    CanPlayLoopSounds = true
                };
                spoolSound = new MyEntity3DSoundEmitter(grid.mainGrid)
                {
                    CanPlayLoopSounds = true
                };
            }

            UpdateHeatStats(totalHeat > 0f);

            if (block.isCapitalFSD && capitalFSD == null)
                capitalFSD = new CapitalFSD(block);
            else if (block.supportsHyperspace && hyperspace == null)
                hyperspace = new HyperspaceSystem(block, grid);

            block.SetWarpSystem(this);
        }

        private void GetPlayerList()
        {
            onlinePlayers.Clear();
            MyAPIGateway.Players.GetPlayers(onlinePlayers);
        }

        public void Wake()
        {
            if (!isSleeping)
                return;

            isSleeping = false;
            GetPlayerList();
        }

        public void UpdateBeforeSimulation()
        {
            if (WarpDriveSession.instance == null || Settings.instance == null || grid == null || grid.mainGrid == null)
                return;

            var mainGrid = grid.mainGrid;

            if (exitEffect != null && --exitEffectTicks <= 0)
                StopExitEffect();

            if (WarpDriveSession.instance.runtime % 300 == 0)
                GetPlayerList();

            if (warpDrives.Count == 0)
            {
                grid.Invalidate();
                return;
            }

            if (primaryDrive != null && primaryDrive.block.MarkedForClose)
            {
                if (warpState != State.idle)
                {
                    if (MyAPIGateway.Multiplayer.IsServer)
                        SendMessage(warnDamagedHUD);

                    Dewarp();
                }

                primaryDrive = null;
            }

            CheckGravityStateChange();

            if (WarpDriveSession.instance.runtime % 10 == 0)
                UpdateHeatStats(true);

            UpdateHeatPower();

            if (warpState == State.charging || warpState == State.active)
                gridMatrix = grid.FindWorldMatrix(controlSeat);

            if (warpState == State.active && currentSpeedPt > 1f)
            {
                gridMatrix.Translation += gridMatrix.Forward * currentSpeedPt;

                if (MyAPIGateway.Multiplayer.IsServer)
                    mainGrid.Teleport(gridMatrix);
            }

            if (warpState == State.charging)
                InSpool();

            if (warpState == State.active)
            {
                if (!MyAPIGateway.Utilities.IsDedicated)
                {
                    if (sound != null)
                    sound.SetPosition(mainGrid.PositionComp.GetPosition());

                    if (loopSound != null)
                    {
                        loopSound.SetPosition(mainGrid.PositionComp.GetPosition());

                        if (!loopSound.IsPlaying)
                            loopSound.PlaySound(WarpSound.CruiseOperatingSound, true);
                    }

                    if (WarpDriveSession.instance.runtime % 30 == 0)
                    {
                        double high = GetCurrentHighDeckMps(GetGravityInfluenceFactor());
                        streakSpeedFraction = high > 1.0 ? (float)MathHelper.Clamp(currentSpeedPt * 60.0 / high, 0.0, 1.0) : 0f;
                    }
                    CruiseStreakFx.Update(mainGrid, gridMatrix, streakSpeedFraction);

                    float shake = GetSupercruiseGravityShakeMagnitude();
                    if (shake > 0.001f)
                    {
                        var activeCockpit = grid?.LocalSeat() as MyCockpit;
                        if (activeCockpit != null)
                            activeCockpit.AddShake(ShakeShaper.Natural(ShakeShaper.EaseGravity(shake), 1.9f));
                    }
                }

                InWarp();
            }

            isSleeping = warpState == State.idle && totalHeat <= 0f;
        }

        private void InWarp()
        {
            if (grid.mainGrid == null)
                return;

            var mainGrid = grid.mainGrid;

            if (WarpDriveSession.instance.runtime % 120 == 0)
            {
                if (mainGrid.Physics?.LinearVelocity.Length() >= 1f)
                {
                    Vector3 drift = mainGrid.Physics.LinearVelocity;
                    foreach (IMyCubeGrid connectedGrid in grid.gridGroup)
                        if (connectedGrid.Physics != null)
                            connectedGrid.Physics.LinearVelocity -= drift;
                }

                GyroNerfer(true);
            }

            PlayerO2Pause();

            if (!MyAPIGateway.Multiplayer.IsServer)
            {
                ClientSpeedInput();

                if (currentSpeedPt <= -1f)
                {
                    Dewarp();
                    primaryDrive?.IsRestabilizing();
                    return;
                }

                double tClient = GetGravityInfluenceFactor();
                double lowClient = GetCurrentLowDeckMps(tClient);
                double highClient = GetCurrentHighDeckMps(tClient);
                currentSpeedPt = MathHelper.Lerp(lowClient, highClient, throttleRatio) / 60.0;

                return;
            }

            if (IsInGravity())
            {
                SendMessage(warnPlanetIntHUD);

                Dewarp(inAllowedGravity);

                return;
            }

            IMyEntity obstacle = WarpDrive.ProximityDanger(gridMatrix, grid, currentSpeedPt);
            if (obstacle != null)
            {
                SendMessage(obstacle is IMyCharacter ? warnCharacterHUD : emergencyStopHUD);

                Dewarp(true);
                primaryDrive?.IsRestabilizing();

                return;
            }

            if (!hasEnoughPower)
            {
                SendMessage(warnPowerHUD);
                Dewarp();
                primaryDrive?.IsRestabilizing();

                return;
            }

            if (!primaryFunctional)
            {
                SendMessage(warnDamagedHUD);
                Dewarp();

                return;
            }

            if (primaryDrive.heat >= heatCapacity)
            {
                SendMessage(warnOverheatHUD);
                Dewarp();
                primaryDrive?.IsRestabilizing();

                return;
            }

            if (!MyAPIGateway.Utilities.IsDedicated)
                ClientSpeedInput();

            if (currentSpeedPt <= -1f)
            {
                Dewarp();
                primaryDrive?.IsRestabilizing();

                    return;
                }

            double t = GetGravityInfluenceFactor();
            double lowDeckMps = GetCurrentLowDeckMps(t);
            double highDeckMps = GetCurrentHighDeckMps(t);
            currentSpeedPt = MathHelper.Lerp(lowDeckMps, highDeckMps, throttleRatio) / 60.0;

            if (WarpDriveSession.instance.runtime % 11 == 0)
                BroadcastSpeed();
        }

        public void Draw()
        {
            Vector3D pos, forward;
            double speedPt;
            bool small;
            long id;
            if (TryGetTrailState(out id, out pos, out forward, out speedPt, out small))
                DrawTrail(pos, forward, speedPt, small);
        }

        public bool TryGetTrailState(out long id, out Vector3D pos, out Vector3D forward, out double speedPt, out bool small)
        {
            id = 0L;
            pos = forward = Vector3D.Zero;
            speedPt = 0.0;
            small = false;

            var mainGrid = grid?.mainGrid;
            if (warpState != State.active || mainGrid == null || mainGrid.MarkedForClose || mainGrid.Physics == null)
                return false;

            id = mainGrid.EntityId;
            pos = mainGrid.Physics.CenterOfMassWorld;
            forward = gridMatrix.Forward;
            speedPt = currentSpeedPt;
            small = mainGrid.GridSizeEnum == MyCubeSize.Small;
            return true;
        }

        public static void DrawTrail(Vector3D pos, Vector3D forward, double speedPt, bool small)
        {
            DrawCruiseLine(pos, forward, speedPt, small, Color.CornflowerBlue, 1000, 180);

            if (speedPt < 316.6666)
                DrawCruiseLine(pos, forward, speedPt, small, Color.Indigo, 800, 220);

            if (speedPt <= 1f)
                return;

            DrawCruiseLine(pos, forward, speedPt, small, Color.SteelBlue, 1200, 240);

            if (speedPt > 316.6666)
                DrawCruiseLine(pos, forward, speedPt, small, Color.LightGoldenrodYellow, 1500, 90);
        }

        private static void DrawCruiseLine(Vector3D pos, Vector3D forward, double speedPt, bool small, Vector4 color, double behind, double ahead)
        {
            try
            {
                Vector3D startPos = pos + (forward * (small ? ahead / 2 : ahead));
                Vector3D endPos = pos - (forward * ((small ? behind / 2 : behind) - (speedPt / 3)));
                MyStringId material = MyStringId.GetOrCompute("SciFiEngineThrustMiddle");
                float thickness = small ? 1.5f : 3.5f;

                var camera = MyAPIGateway.Session?.Camera;
                if (camera != null)
                {
                    double distance = Vector3D.Distance(camera.Position, pos);
                    float farThickness = (float)(distance * 0.0015);
                    if (farThickness > thickness)
                    {
                        thickness = farThickness;
                        double stretch = distance / 20000.0;
                        startPos = pos + (startPos - pos) * Math.Max(1.0, stretch * 0.25);
                        endPos = pos + (endPos - pos) * Math.Max(1.0, stretch);
                    }
                }

                Vector4 glow = color * MyUtils.GetRandomFloat(0.14f, 0.2f);
                MySimpleObjectDraw.DrawLine(startPos, endPos, material, ref glow, thickness * 6f);
                MySimpleObjectDraw.DrawLine(startPos, endPos, material, ref color, thickness);
            }
            catch { }
        }

        private void SpawnCruiseExitFX(MyCubeGrid mainGrid)
        {
            if (mainGrid == null)
                return;

            try
            {
                var iGrid = (IMyCubeGrid)mainGrid;
                Vector3D direction = gridMatrix.Forward.LengthSquared() > 0.5 ? gridMatrix.Forward : mainGrid.WorldMatrix.Forward;
                Vector3D up = Math.Abs(Vector3D.Dot(direction, Vector3D.Up)) > 0.95 ? Vector3D.Forward : Vector3D.Up;
                Vector3D position = mainGrid.PositionComp.WorldAABB.Center + direction * (mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax() + 8.0);

                float width = Math.Max(iGrid.LocalAABB.Width, iGrid.LocalAABB.Height);
                float scale = mainGrid.GridSizeEnum == MyCubeSize.Large
                    ? MathHelper.Clamp(width / 15f, 1.5f, 5.0f)
                    : MathHelper.Clamp(width / 8f, 0.8f, 2.5f);

                MatrixD matrix = MatrixD.CreateWorld(position, direction, up);
                MyParticleEffect flash;
                if (MyParticlesManager.TryCreateParticleEffect("HyperspaceJumpArrival", ref matrix, ref position, uint.MaxValue, out flash))
                    flash.UserScale = scale;

                StopExitEffect();
                Vector3D warpPos = position;
                MatrixD warpMatrix = MatrixD.CreateWorld(warpPos, -direction, up);
                if (MyParticlesManager.TryCreateParticleEffect("WarpExit", ref warpMatrix, ref warpPos, uint.MaxValue, out exitEffect))
                {
                    BoundingBox localBox = iGrid.LocalAABB;
                    exitEffect.UserScale = Math.Max(localBox.Width, localBox.Height) / (mainGrid.GridSizeEnum == MyCubeSize.Large ? 60 : 30) * 0.5f;
                    exitEffectTicks = 120;
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.Error("[Supercruise] SpawnCruiseExitFX error: " + ex);
            }
        }

        public bool IsPilot(IMyPlayer player)
        {
            return controlSeat != null && player?.Character?.Parent?.EntityId == controlSeat.EntityId;
        }

        public void RequestToggle(WarpDrive drive, IMyPlayer player)
        {
            if (!MyAPIGateway.Multiplayer.IsServer || drive?.block == null || player == null)
                return;

            State pressedState = warpState;
            Toggle(drive, player);

            if (warpState != pressedState)
                return;

            PlaySpoolStop(drive, player.IdentityId);
        }

        public void PlaySpoolStop(WarpDrive drive, long identityId)
        {
            if (drive?.block == null || identityId == 0L)
                return;

            if (identityId != MyAPIGateway.Session?.Player?.IdentityId)
            {
                ulong steamId = MyAPIGateway.Multiplayer.IsServer ? MyAPIGateway.Players.TryGetSteamId(identityId) : 0UL;
                if (steamId != 0UL)
                    MyAPIGateway.Multiplayer.SendMessageTo(WarpDriveSession.warpStatePacket,
                        MyAPIGateway.Utilities.SerializeToBinary(new WarpStateMessage { entityId = drive.block.EntityId, spoolStop = true }), steamId);
            }
            else if (sound != null)
            {
                sound.PlaySound(WarpSound.SpoolStop, true, force2D: true, alwaysHearOnRealistic: true);
                sound.VolumeMultiplier = 1.5f;
            }
        }

        public void AddJumpHeat(WarpDrive drive, double meters)
        {
            float gain = Settings.instance?.heatGain ?? 1f;
            if (drive == null || gain <= 0f || meters <= 0.0)
                return;

            drive.heat += (float)(meters / 100000.0) * gain;
            Wake();
        }

        public void MaxOutHeat(WarpDrive drive)
        {
            if (drive == null || (Settings.instance?.heatGain ?? 1f) <= 0f)
                return;

            UpdateHeatStats(false);
            drive.heat = Math.Max(drive.heat, GetHeatCapacity(drive, cachedActiveSinks, cachedActiveSmallSinks));
            Wake();
        }

        public string HeatBlocker(WarpDrive drive)
        {
            UpdateHeatStats(true);
            if (totalHeat > drive.heat)
                return warnCoolingHUD;
            if (drive.heat >= GetHeatCapacity(drive, cachedActiveSinks, cachedActiveSmallSinks))
                return warnOverheatHUD;
            return null;
        }

        private void Toggle(WarpDrive drive, IMyPlayer player)
        {
            Wake();

            if (warpState == State.idle)
            {
                IMyShipController seat = player.Character?.Parent as IMyShipController;
                if (seat?.CubeGrid == null || !grid.Contains((MyCubeGrid)seat.CubeGrid) || !hasEnoughPower)
                    return;

                if (StopOtherDriveMode(this, player.IdentityId))
                    return;

                if (drive.isRestabilizing)
                {
                    SendMessage(warnRestabilizingHUD, 2f, "White", player.IdentityId);
                    return;
                }

                if (!IsDriveFunctional(drive))
                {
                    SendMessage(warnDamagedHUD, 5f, "Red", player.IdentityId);
                    return;
                }

                if ((!Settings.instance.AllowInSafeZone && !MySessionComponentSafeZones.IsActionAllowed(grid.mainGrid.PositionComp.WorldAABB.Center, MySafeZoneAction.Damage))
                    || WarpDrive.ProximityDanger(grid.FindWorldMatrix(seat), grid, 0, true) != null)
                {
                    SendMessage(warnProximityHUD, 2f, "Red", player.IdentityId);
                    return;
                }

                StartCharging(drive, player.IdentityId, seat);
            }
            else
            {
                if (!IsPilot(player))
                {
                    SendMessage(warnDriveInUseHUD, 5f, "Red", player.IdentityId);
                    return;
                }

                Dewarp();
                primaryDrive?.IsRestabilizing();
            }
        }

        public bool StopOtherDriveMode(object pressed, long playerId)
        {
            bool server = MyAPIGateway.Multiplayer.IsServer;
            var pressedSeat = HyperspaceSystem.SeatOf(grid, playerId);
            if (pressed != this && warpState != State.idle)
            {
                if (!server)
                    WarpDriveSession.instance?.TransmitToggleWarp(primaryDrive?.block);
                else if (controlSeat == null || pressedSeat != controlSeat)
                    SendMessage(warnDriveInUseHUD, 5f, "Red", playerId);
                else
                {
                    Dewarp();
                    primaryDrive?.IsRestabilizing();
                }
                return true;
            }

            if (pressed != hyperspace && hyperspace != null && hyperspace.state != HyperspaceSystem.HyperState.idle)
            {
                if (hyperspace.state == HyperspaceSystem.HyperState.active)
                    SendMessage(warnJumpActiveHUD, 5f, "Red", playerId, server ? HudRoute.Server : HudRoute.Local);
                else if (!server)
                    HyperspaceControls.OnJumpButtonPressed(hyperspace.hostDrive?.block);
                else if (hyperspace.controlSeat != null && pressedSeat != hyperspace.controlSeat)
                    SendMessage(warnDriveInUseHUD, 5f, "Red", playerId);
                else
                    hyperspace.AbortJump("FS DRIVE SPOOLING DOWN - JUMP CANCELLED");
                return true;
            }

            if (pressed != capitalFSD && capitalFSD != null && capitalFSD.state != CapitalFSD.CapState.idle)
            {
                if (capitalFSD.state == CapitalFSD.CapState.jumpIn || capitalFSD.state == CapitalFSD.CapState.transit || capitalFSD.state == CapitalFSD.CapState.jumpOut)
                    SendMessage(warnJumpActiveHUD, 5f, "Red", playerId, server ? HudRoute.Server : HudRoute.Local);
                else if (!server)
                    HyperspaceControls.OnJumpButtonPressed(capitalFSD.hostDrive?.block);
                else if (capitalFSD.GetShipController() != null && pressedSeat != capitalFSD.GetShipController())
                    SendMessage(warnDriveInUseHUD, 5f, "Red", playerId);
                else
                    capitalFSD.AbortJump("FS DRIVE SPOOLING DOWN - JUMP CANCELLED");
                return true;
            }

            return false;
        }

        private void BroadcastState(bool clearSpeed = false)
        {
            if (!MyAPIGateway.Multiplayer.IsServer || primaryDrive?.block == null)
                return;

            MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.warpStatePacket,
                MyAPIGateway.Utilities.SerializeToBinary(new WarpStateMessage
                {
                    entityId = primaryDrive.block.EntityId,
                    state = (int)warpState,
                    speed = currentSpeedPt,
                    spoolTicksRemaining = warpState == State.charging ? (int)Math.Max(0L, spoolFinishTick - WarpDriveSession.instance.runtime) : 0,
                    enemyDelay = enemyInRange,
                    clearSpeed = clearSpeed,
                    cockpitId = controlSeat?.EntityId ?? 0
                }));
        }

        public void ApplyState(WarpDrive drive, WarpStateMessage message)
        {
            if (drive == null || message == null || MyAPIGateway.Multiplayer.IsServer)
                return;

            if (message.spoolStop)
            {
                if (sound != null)
                {
                    sound.PlaySound(WarpSound.SpoolStop, true, force2D: true, alwaysHearOnRealistic: true);
                    sound.VolumeMultiplier = 1.5f;
                }

                return;
            }

            Wake();

            State newState = (State)message.state;

            if (newState == State.idle)
            {
                if (warpState != State.idle && drive == primaryDrive)
                    Dewarp(message.clearSpeed);

                return;
            }

            primaryDrive = drive;
            isPrototech = IsPrototech(drive);
            IMyEntity seat;
            controlSeat = MyAPIGateway.Entities.TryGetEntityById(message.cockpitId, out seat) ? seat as IMyShipController : null;

            if (newState == State.charging)
            {
                if (warpState != State.charging)
                {
                    warpState = State.charging;
                    UpdateHeatStats(true);
                    spoolTotalTicks = message.spoolTicksRemaining;
                }
                else if (message.spoolTicksRemaining > spoolTotalTicks)
                {
                    spoolTotalTicks = message.spoolTicksRemaining;
                }

                spoolFinishTick = WarpDriveSession.instance.runtime + message.spoolTicksRemaining;
                enemyInRange = message.enemyDelay;
                return;
            }

            currentSpeedPt = message.speed;
            double tState = GetGravityInfluenceFactor();
            double lowState = GetCurrentLowDeckMps(tState);
            double highState = GetCurrentHighDeckMps(tState);
            throttleRatio = MathHelper.Clamp((message.speed * 60.0 - lowState) / Math.Max(1.0, highState - lowState), 0.0, 1.0);

            if (warpState != State.active)
            {
                warpState = State.active;
                gridMatrix = grid.FindWorldMatrix(controlSeat);
                GyroNerfer(true);
                GetOnboardPlayers();
                
                StopParticleEffect();
                spoolSound?.StopSound(true);
                spoolSoundStarted = false;
                cruiseRampStarted = false;

                if (sound != null)
                {
                    sound.PlaySound(isPrototech ? WarpSound.CruiseStartSoundProto : WarpSound.CruiseStartSound, true);
                    sound.VolumeMultiplier = isPrototech ? 1f : 1.5f;
                }

                if (loopSound != null)
                {
                    loopSound.PlaySound(WarpSound.CruiseOperatingSound, true);
                }
            }
        }

        private void ClientSpeedInput()
        {
            IMyPlayer localPlayer = MyAPIGateway.Session?.Player;
            if (localPlayer == null || primaryDrive?.block == null || !IsPilot(localPlayer))
                return;

            bool forwardPressed = MyAPIGateway.Input.IsGameControlPressed(MyControlsSpace.FORWARD);
            bool backwardPressed = MyAPIGateway.Input.IsGameControlPressed(MyControlsSpace.BACKWARD);
            int direction = 0;

            if (forwardPressed && !backwardPressed && speedUpSendToServerTick++ >= 10)
            {
                speedUpSendToServerTick = 0;
                direction = 1;
            }
            else if (backwardPressed && !forwardPressed && speedDownSendToServerTick++ >= 10)
            {
                speedDownSendToServerTick = 0;
                direction = -1;
            }

            if (direction == 0)
                return;

            if (MyAPIGateway.Multiplayer.IsServer)
                ApplySpeedStep(direction);
            else
                WarpDriveSession.instance.TransmitWarpSpeed(primaryDrive.block, direction);
        }

        public void ReadClientSpeedInput(WarpDrive drive, IMyPlayer player, double request)
        {
            if (warpState != State.active || request == 0 || drive == null || drive != primaryDrive || !IsPilot(player))
                return;

            ApplySpeedStep(request > 0 ? 1 : -1);
        }

        private void ApplySpeedStep(int direction)
        {
            if (direction == 0)
                return;

            double currentMps = currentSpeedPt * 60.0;
            double t = GetGravityInfluenceFactor();
            double currentLowMps = GetCurrentLowDeckMps(t);
            double currentHighMps = GetCurrentHighDeckMps(t);

            if (direction < 0 && currentMps <= currentLowMps + 1.0)
            {
                currentSpeedPt = -5.0;
                return;
            }

            double stepMps;
            if (currentMps < 1500.0)
                stepMps = isPrototech ? 100.0 : 50.0;
            else if (currentMps < 5000.0)
                stepMps = isPrototech ? 500.0 : 250.0;
            else if (currentMps < 20000.0)
                stepMps = isPrototech ? 2000.0 : 1000.0;
            else
                stepMps = isPrototech ? 5000.0 : 2500.0;

            double newMps = currentMps + (direction * stepMps);

            if (direction < 0 && newMps < currentLowMps)
                newMps = currentLowMps;

            newMps = MathHelper.Clamp(newMps, currentLowMps, currentHighMps);
            currentSpeedPt = newMps / 60.0;
            throttleRatio = MathHelper.Clamp((newMps - currentLowMps) / Math.Max(1.0, currentHighMps - currentLowMps), 0.0, 1.0);
        }

        private void BroadcastSpeed()
        {
            if (!MyAPIGateway.Multiplayer.IsServer || primaryDrive?.block == null)
                return;

            MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.warpSpeedPacket,
                MyAPIGateway.Utilities.SerializeToBinary(new SpeedMessage
                {
                    entityId = primaryDrive.block.EntityId,
                    warpSpeed = currentSpeedPt
                }));
        }

        public void ApplyServerSpeed(double speed)
        {
            if (MyAPIGateway.Multiplayer.IsServer || warpState != State.active)
                return;

            currentSpeedPt = speed;
            double t = GetGravityInfluenceFactor();
            double lowMps = GetCurrentLowDeckMps(t);
            double highMps = GetCurrentHighDeckMps(t);
            throttleRatio = MathHelper.Clamp((speed * 60.0 - lowMps) / Math.Max(1.0, highMps - lowMps), 0.0, 1.0);
        }

        public bool Contains(WarpDrive drive)
        {
            return grid.Contains((MyCubeGrid)drive.block.CubeGrid);
        }

        private bool inTransit
        {
            get
            {
                if (warpState == State.active)
                    return true;
                if (hyperspace != null && hyperspace.state == HyperspaceSystem.HyperState.active)
                    return true;
                return capitalFSD != null && (capitalFSD.state == CapitalFSD.CapState.jumpIn || capitalFSD.state == CapitalFSD.CapState.transit || capitalFSD.state == CapitalFSD.CapState.jumpOut);
            }
        }

        public void WatchOccupants(bool on)
        {
            playersInWarpList.Clear();
            playerOxygenSnapshot.Clear();
            MyAPIGateway.Session?.OxygenProviderSystem?.RemoveOxygenGenerator(this);

            if (!on || grid?.gridGroup == null)
                return;

            GetPlayerList();
            GetOnboardPlayers();
        }

        public void HoldOccupantAir()
        {
            if (inTransit && warpState != State.active)
                PlayerO2Pause();
        }

        private void GetOnboardPlayers()
        {
            foreach (MyCubeGrid connectedGrid in grid.gridGroup)
            {
                foreach (var block in connectedGrid.GetFatBlocks())
                {
                    var pilot = (block as IMyCockpit)?.Pilot ?? (block as IMyCryoChamber)?.Pilot;
                    if (pilot == null)
                        continue;

                    foreach (var onlinePlayer in onlinePlayers)
                    {
                        if (onlinePlayer.Character == null || onlinePlayer.Character.EntityId != pilot.EntityId || playersInWarpList.Contains(onlinePlayer))
                            continue;

                        playersInWarpList.Add(onlinePlayer);

                        var oxygenComponent = onlinePlayer.Character.Components?.Get<MyCharacterOxygenComponent>();
                        if (oxygenComponent != null && oxygenComponent.EnvironmentOxygenLevel >= MyCharacterOxygenComponent.LOW_OXYGEN_RATIO)
                    playerOxygenSnapshot[onlinePlayer.IdentityId] = oxygenComponent.SuitOxygenLevel;
                    }
                }
            }

            MyAPIGateway.Session.OxygenProviderSystem.RemoveOxygenGenerator(this);
            if (playerOxygenSnapshot.Count > 0)
                MyAPIGateway.Session.OxygenProviderSystem.AddOxygenGenerator(this);
        }

        public bool IsPlayerSeated(long characterEntityId)
        {
            if (!inTransit)
                return false;

            foreach (var player in playersInWarpList)
            {
                if (player?.Character != null && player.Character.EntityId == characterEntityId)
                    return playerOxygenSnapshot.ContainsKey(player.IdentityId);
            }

            return false;
        }
        
        private void PlayerO2Pause()
        {
            foreach (var player in playersInWarpList)
            {
                if (player?.Character == null)
                    continue;

                float snapshot;
                if (!playerOxygenSnapshot.TryGetValue(player.IdentityId, out snapshot))
                    continue;

                var oxygenComponent = player.Character.Components?.Get<MyCharacterOxygenComponent>();
                if (oxygenComponent != null && oxygenComponent.SuitOxygenLevel != snapshot)
                    oxygenComponent.SuitOxygenLevel = snapshot;
            }
        }

        public float GetOxygenForPosition(Vector3D worldPoint)
        {
            return 1f;
        }

        public bool IsPositionInRange(Vector3D worldPoint)
        {
            if (!inTransit)
                return false;

            foreach (var player in playersInWarpList)
            {
                if (player?.Character != null && playerOxygenSnapshot.ContainsKey(player.IdentityId) && player.Character.WorldAABB.Contains(worldPoint) != ContainmentType.Disjoint)
                    return true;
            }

            return false;
        }

        public static void PlayerO2DamagePause(object target, ref MyDamageInformation info, IReadOnlyList<WarpSystem> systems)
        {
            if (info.Type != MyDamageType.Asphyxia && info.Type != MyDamageType.LowPressure)
                return;

            var character = target as IMyCharacter;
            if (character == null)
                return;

            foreach (WarpSystem system in systems)
            {
                if (system != null && system.IsPlayerSeated(character.EntityId))
                {
                    info.Amount = 0f;
                    return;
                }
            }
        }

        public bool OccupantLeft(long identityId)
        { //Stops cruise on player(s) standing up during cruise
            if (!MyAPIGateway.Multiplayer.IsServer || !inTransit)
                return false;

            if (!playersInWarpList.Any(player => player != null && player.IdentityId == identityId))
                return false;

            if (warpState != State.active)
            {
            foreach (var player in playersInWarpList)
            {
                if (player != null)
                    HudEvents.Post(grid?.mainGrid?.EntityId ?? 0L, player.IdentityId, warnNotSeatedHUD, HudSeverity.Critical, HudRoute.Server, 5f);
            }

                if (hyperspace != null && hyperspace.state == HyperspaceSystem.HyperState.active)
                    hyperspace.EmergencyDrop(warnNotSeatedHUD);
                if (capitalFSD != null && (capitalFSD.state == CapitalFSD.CapState.jumpIn || capitalFSD.state == CapitalFSD.CapState.transit))
                    capitalFSD.EmergencyDrop(warnNotSeatedHUD);
                WatchOccupants(false);
                return true;
            }

            foreach (var player in playersInWarpList)
            {
                if (player != null)
                    HudEvents.Post(grid?.mainGrid?.EntityId ?? 0L, player.IdentityId, warnNotSeatedHUD, HudSeverity.Critical, HudRoute.Server, 5f);
            }

            Dewarp(true);
            primaryDrive?.IsRestabilizing();
            return true;
        }
        
        public void PilotLeft(IMyShipController cockpit)
        {//Stops spool on pilot standing up during spool
            if (!MyAPIGateway.Multiplayer.IsServer || warpState == State.idle || cockpit == null || controlSeat?.EntityId != cockpit.EntityId)
                return;

            Dewarp(warpState == State.active);
            primaryDrive?.IsRestabilizing();
        }

        public void PilotDisconnected(long identityId)
        {
            if (!MyAPIGateway.Multiplayer.IsServer || warpState == State.idle || pilotId == 0 || identityId != pilotId)
                return;

            Dewarp(true);
            primaryDrive?.IsRestabilizing();
        }

        public bool ConnectedStatic(IMyCubeGrid myGrid)
        {
            if (myGrid == null)
                return false;

            var attachedList = new List<IMyCubeGrid>();
            MyAPIGateway.GridGroups.GetGroup(myGrid, GridLinkTypeEnum.Physical, attachedList);

            if (attachedList.Count > 1)
            {
                foreach (var attachedGrid in attachedList)
                {
                    if (attachedGrid != null)
                    {
                        if (attachedGrid.IsStatic)
                            return true;
                    }
                }
            }
            return false;
        }

        private void StartCharging(WarpDrive drive, long playerID, IMyShipController seat)
        {
            if (grid.mainGrid == null)
                return;

            if (IsInGravity())
            {
                SendMessage(warnPlanetIntHUD, 5f, "Red", playerID);
                return;
            }

            if (grid.isStatic || ConnectedStatic(grid.mainGrid))
            {
                SendMessage(warnIsStaticHUD, 5f, "Red", playerID);
                return;
            }

            string hyperdictionBlock = HyperdictionRules.JumpBlocker(grid.mainGrid, false);
            if (hyperdictionBlock != null)
            {
                SendMessage(hyperdictionBlock, 4f, "Red", playerID);
                return;
            }

            UpdateHeatStats(true);

            bool prototech = IsPrototech(drive);
            float capacity = GetHeatCapacity(drive, cachedActiveSinks, cachedActiveSmallSinks);

            if (totalHeat > drive.heat)
            {
                SendMessage(warnCoolingHUD, 5f, "Red", playerID);
                return;
            }

            if (drive.heat >= capacity)
            {
                SendMessage(warnOverheatHUD, 5f, "Red", playerID);
                return;
            }

            primaryDrive = drive;
            isPrototech = prototech;
            heatCapacity = capacity;

            warpState = State.charging;
            startChargeRuntime = WarpDriveSession.instance.runtime;
            powerCheckTick = 0;

            enemyInRange = Settings.instance.AllowToDetectEnemyGrids && WarpDrive.EnemyProximityCharge(grid.mainGrid);
            GetSpoolTimer();

            pilotId = playerID;
            controlSeat = seat;

            BroadcastState();
        }

        private void GetSpoolTimer()
        {
            Settings settings = Settings.instance;
            double seconds = isPrototech ? settings.PrototechJump : settings.DelayJump;

            if (settings.AllowToDetectEnemyGrids && enemyInRange)
                seconds = Math.Max(seconds, settings.DelayJumpIfEnemyIsNear);

            spoolFinishTick = startChargeRuntime + (long)(seconds * 60);
            spoolTotalTicks = (long)(seconds * 60);
        }

        public bool spoolDelayedByEnemy { get { return warpState == State.charging && enemyInRange && (Settings.instance?.AllowToDetectEnemyGrids ?? false); } }

        public float spoolSecondsLeft
        {
            get
            {
                if (warpState != State.charging || WarpDriveSession.instance == null)
                    return 0f;
                return Math.Max(0L, spoolFinishTick - WarpDriveSession.instance.runtime) / 60f;
            }
        }

        public float spoolProgress
        {
            get
            {
                if (spoolTotalTicks <= 0)
                    return 0f;
                return MathHelper.Clamp(1f - spoolSecondsLeft * 60f / spoolTotalTicks, 0f, 1f);
            }
        }

        public float displayPowerMW { get { return primaryFunctional && primaryDrive != null ? primaryDrive.requiredPower : 0f; } }

        private void StartWarp()
        {
            warpState = State.active;

            GyroNerfer(true);

            gridMatrix = grid.FindWorldMatrix(controlSeat);

            double t = GetGravityInfluenceFactor();
            double localLowMps = GetCurrentLowDeckMps(t);
            double localHighMps = GetCurrentHighDeckMps(t);
            double baseStartMps = inAllowedGravity ? 1000.0 : ((Settings.instance?.startSpeed ?? (1000.0 / 60.0)) * 60.0);
            double clampedStartMps = MathHelper.Clamp(baseStartMps, localLowMps, localHighMps);
            currentSpeedPt = clampedStartMps / 60.0;
            throttleRatio = MathHelper.Clamp((clampedStartMps - localLowMps) / Math.Max(1.0, localHighMps - localLowMps), 0.0, 1.0);

            GetOnboardPlayers();

            BroadcastState();

            StopParticleEffect();
            spoolSound?.StopSound(true);
            spoolSoundStarted = false;
            cruiseRampStarted = false;

            if (sound != null)
            {
                sound.PlaySound(isPrototech ? WarpSound.CruiseStartSoundProto : WarpSound.CruiseStartSound, true);
                sound.VolumeMultiplier = isPrototech ? 1f : 1.5f;
            }

            if (loopSound != null)
            {
                loopSound.PlaySound(WarpSound.CruiseOperatingSound, true);
            }
        }

        public void GyroNerfer(bool cruising, float share = 0.25f)
        {
            if (MyAPIGateway.Utilities.IsDedicated)
                return;

            if (!cruising)
            {
                foreach (var pair in gyroBlocks)
                {
                    if (pair.Key != null && !pair.Key.Closed)
                        pair.Key.GyroStrengthMultiplier = pair.Value;
                }
                gyroBlocks.Clear();
                return;
            }

            if (grid == null)
                return;

            foreach (MyCubeGrid g in grid.gridGroup)
            {
                foreach (MyCubeBlock block in g.GetFatBlocks())
                {
                    IMyGyro gyro = block as IMyGyro;
                    if (gyro == null || gyroBlocks.ContainsKey(gyro))
                        continue;

                    gyroBlocks[gyro] = gyro.GyroStrengthMultiplier;
                    gyro.GyroStrengthMultiplier = gyro.GyroStrengthMultiplier * share;
                }
            }
        }

        private bool IsDriveFunctional(WarpDrive drive)
        {
            HashSet<WarpDrive> gridDrives;
            return drive?.block != null && !drive.block.MarkedForClose && drive.block.CubeGrid != null && !drive.block.CubeGrid.MarkedForClose
                && warpDrives.TryGetValue(drive.block.CubeGrid, out gridDrives) && gridDrives.Contains(drive)
                && drive.block.IsFunctional && drive.block.IsWorking;
        }

        public static bool IsPrototech(WarpDrive drive)
        {
            return drive?.block != null && new[] { "PrototechFSDriveLarge", "PrototechFSDriveLarge_S", "PrototechFSDriveSmall", "PrototechFSDriveSmall_S" }.Contains(drive.block.BlockDefinition.SubtypeId);
        }

        public static bool IsClassS(WarpDrive drive)
        {
            return drive?.block != null && new[] { "PrototechFSDriveLarge_S", "PrototechFSDriveSmall_S" }.Contains(drive.block.BlockDefinition.SubtypeId);
        }

        public static bool IsSmallDrive(WarpDrive drive)
        {
            return drive?.block != null && new[] { "FSDriveSmall", "FSDriveSmall_A", "PrototechFSDriveSmall", "PrototechFSDriveSmall_S" }.Contains(drive.block.BlockDefinition.SubtypeId);
        }

        public void Dewarp(bool collision = false)
        {
            GyroNerfer(false);
            hasEnoughPower = true;

            Wake();

            var mainGrid = grid?.mainGrid;

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                StopParticleEffect();

                if (warpState == State.active)
                    SpawnCruiseExitFX(mainGrid);

                if (loopSound != null)
                {
                    if (mainGrid != null)
                        loopSound.SetPosition(mainGrid.PositionComp.GetPosition());

                    if (warpState == State.active)
                        loopSound.PlaySound(WarpSound.CruiseRampDownSound, true);
                    else
                    loopSound.StopSound(true);
                }

                spoolSound?.StopSound(true);
                if (warpState == State.charging && spoolSound != null)
                {
                    if (mainGrid != null)
                        spoolSound.SetPosition(mainGrid.PositionComp.GetPosition());
                    spoolSound.VolumeMultiplier = 3f;
                    spoolSound.PlaySound(WarpSound.SpoolDown, true);
                }
                spoolSoundStarted = false;
                cruiseRampStarted = false;

                if (sound != null)
                {
                    if (mainGrid != null)
                sound.SetPosition(mainGrid.PositionComp.GetPosition());

                    sound.StopSound(warpState == State.active);

                    if (warpState == State.active)
                    {
                        sound.PlaySound(isPrototech ? WarpSound.CruiseEndSoundProto : WarpSound.CruiseEndSound, true);
                        sound.VolumeMultiplier = 1;
                    }
                    else if (warpState == State.charging && IsPilot(MyAPIGateway.Session?.Player))
                    {
                        sound.PlaySound(WarpSound.SpoolStop, true, force2D: true, alwaysHearOnRealistic: true);
                        sound.VolumeMultiplier = 1.5f;
                    }
                }
            }

            if (warpState == State.active && mainGrid?.Physics != null)
            {
                Vector3 drift = mainGrid.Physics.LinearVelocity;
                foreach (IMyCubeGrid connectedGrid in grid.gridGroup)
                    if (connectedGrid != mainGrid && connectedGrid.Physics != null)
                        connectedGrid.Physics.LinearVelocity -= drift;

                if (collision)
                    mainGrid.Physics.ClearSpeed();
                else
                    mainGrid.Physics.LinearVelocity = Vector3.Zero;
            }

            if (warpState != State.idle)
            {
                warpState = State.idle;
                BroadcastState(collision);
            }

            currentSpeedPt = Settings.GetShared().startSpeed;
            throttleRatio = 0.0;
            enemyInRange = false;

                playersInWarpList.Clear();
                playerOxygenSnapshot.Clear();
            MyAPIGateway.Session?.OxygenProviderSystem?.RemoveOxygenGenerator(this);

            pilotId = 0;
            controlSeat = null;
        }

        private void InSpool()
        {
            if (grid.mainGrid == null)
                return;

            var mainGrid = grid.mainGrid;

            if (MyAPIGateway.Multiplayer.IsServer)
            {
                if (!primaryFunctional)
                {
                SendMessage(warnDamagedHUD);
                Dewarp();
                return;
                }

            if (!hasEnoughPower)
                {
                SendMessage(warnPowerHUD);
                Dewarp();
                return;
                }

            if (IsInGravity())
                {
                SendMessage(warnPlanetIntHUD);
                Dewarp();
                return;
                }

                if (grid.isStatic || ConnectedStatic(mainGrid))
                {
                SendMessage(warnIsStaticHUD);
                Dewarp();
                return;
                }

                if (Settings.instance.AllowToDetectEnemyGrids && WarpDriveSession.instance.runtime % 30 == 0)
                {
                    bool enemyFound = WarpDrive.EnemyProximityCharge(mainGrid);
                    if (enemyFound != enemyInRange)
                    {
                        enemyInRange = enemyFound;
                        GetSpoolTimer();
                        BroadcastState();
                    }
                }

                if (WarpDriveSession.instance.runtime >= spoolFinishTick)
                {
                    StartWarp();
                return;
                }
            }

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                long ticksLeft = spoolFinishTick - WarpDriveSession.instance.runtime;

                if (ticksLeft <= 600)
                {
                    if (!spoolSoundStarted && spoolSound != null)
                    {
                        spoolSoundStarted = true;
                        spoolSound.PlaySound(isPrototech ? WarpSound.CruiseSpoolSoundProto : WarpSound.CruiseSpoolSound, true);
                        spoolSound.VolumeMultiplier = isPrototech ? 1 : 3;
                    }
                }
                else if (spoolSoundStarted)
                {
                    spoolSoundStarted = false;
                    spoolSound?.StopSound(true);
                }

                if (effect == null)
                {
                    if (ticksLeft <= 240)
                        PlayParticleEffect();
                }
                else if (ticksLeft > 240)
                    StopParticleEffect(true);

                if (sound != null)
                {
                    if (ticksLeft <= 240)
                    {
                        if (!cruiseRampStarted)
                        {
                            cruiseRampStarted = true;
                            sound.PlaySound(WarpSound.CruiseRampUpSound, true);
                            sound.VolumeMultiplier = 1;
                        }
                    }
                    else if (cruiseRampStarted)
                    {
                        cruiseRampStarted = false;
                        sound.StopSound(true);
                    }
                }

                if (effect != null)
                    effect.WorldMatrix = MatrixD.CreateWorld(effect.WorldMatrix.Translation, -gridMatrix.Forward, gridMatrix.Up);

                UpdateParticleEffect();
            }
        }

        public bool IsInGravity()
        {
            if (grid?.mainGrid == null)
                    return true;

            float gravity = GridGravityNow();

            if (!Settings.instance.AllowInGravity)
                return gravity > 0.01f;

            if (gravity <= 0f || grid.mainGrid.Physics == null)
                return false;

            var closestPlanet = NearestPlanet();
            if (closestPlanet == null)
                return false;

            float surfaceG = GetPlanetSurfaceGravity(closestPlanet);
            float maxGravPct = MathHelper.Clamp(Settings.instance?.MaxGravityMultiplier ?? 0.9f, 0.0f, 0.9f);
            if (surfaceG > 0.01f && (gravity / surfaceG) >= maxGravPct)
                return true;

            Vector3D centerOfMassWorld = grid.mainGrid.Physics.CenterOfMassWorld;
            Vector3D planetCenter = closestPlanet.PositionComp.GetPosition();
            Vector3D closestSurface = closestPlanet.GetClosestSurfacePointGlobal(ref centerOfMassWorld);
            double altitude = (centerOfMassWorld - planetCenter).Length() - (closestSurface - planetCenter).Length();

            double requiredDropAltitude = GetProportionalDropAltitude(closestPlanet);
            return altitude < requiredDropAltitude;
        }

        public double AltitudeDropProgress()
        {
            var planet = NearestPlanet();
            if (planet == null || grid?.mainGrid?.Physics == null)
                return 0.0;

            Vector3D centerOfMassWorld = grid.mainGrid.Physics.CenterOfMassWorld;
            Vector3D planetCenter = planet.PositionComp.GetPosition();
            Vector3D closestSurface = planet.GetClosestSurfacePointGlobal(ref centerOfMassWorld);
            double altitude = (centerOfMassWorld - planetCenter).Length() - (closestSurface - planetCenter).Length();
            double dropAltitude = GetProportionalDropAltitude(planet);
            return dropAltitude > 0.0 ? MathHelper.Clamp((2.0 * dropAltitude - altitude) / dropAltitude, 0.0, 1.0) : 0.0;
        }

        public static float GetPlanetSurfaceGravity(MyPlanet planet)
        {
            if (planet == null) return 1.0f;
            float surfaceGrav;
            if (!PlanetSurfaceGravCache.TryGetValue(planet.EntityId, out surfaceGrav))
            {
                if (planet.Generator != null && planet.Generator.SurfaceGravity > 0f)
                {
                    surfaceGrav = planet.Generator.SurfaceGravity;
                }
                else
                {
                    Vector3D center = planet.PositionComp.GetPosition();
                    Vector3D testPos = center + Vector3D.Up * Math.Max(planet.AverageRadius, 1000.0);
                    Vector3D surfacePoint = planet.GetClosestSurfacePointGlobal(ref testPos);
                    float naturalInterference;
                    surfaceGrav = MyAPIGateway.Physics.CalculateNaturalGravityAt(surfacePoint, out naturalInterference).Length() / earthGravity;
                    if (surfaceGrav <= 0.01f) surfaceGrav = 1.0f;
                }
                PlanetSurfaceGravCache[planet.EntityId] = surfaceGrav;
            }
            return surfaceGrav;
        }

        public double GetProportionalDropAltitude(MyPlanet planet)
        {
            if (planet == null) return 0.0;

            double gravScale = MathHelper.Clamp(GetPlanetSurfaceGravity(planet), 0.5f, 1.5f);
            return planet.AverageRadius * 0.05 * gravScale * (Settings.instance?.MinAltitudeMultiplier ?? 1.0f);
        }

        public double GetGravityInfluenceFactor()
        {
            if (grid?.mainGrid == null) return 0.0;
            float currentG = GridGravityNow();
            if (currentG <= 0.001f) return 0.0;

            MyPlanet planet = NearestPlanet();
            float surfaceG = GetPlanetSurfaceGravity(planet);

            double edge = Math.Min(0.05 / surfaceG, 0.5);
            double maxGravPct = MathHelper.Clamp(Settings.instance?.MaxGravityMultiplier ?? 0.9f, 0.01f, 0.9f);
            double ratio = MathHelper.Clamp((currentG / surfaceG - edge) / Math.Max(maxGravPct - edge, 0.001), 0.0, 1.0);
            return Math.Pow(ratio, 0.285);
        }

        public float GetSupercruiseGravityShakeMagnitude()
        {
            if (grid?.mainGrid?.Physics == null) return 0f;
            float currentG = GridGravityNow();
            if (currentG <= 0.001f) return 0f;

            MyPlanet closestPlanet = NearestPlanet();
            if (closestPlanet == null) return 0f;

            float surfaceG = GetPlanetSurfaceGravity(closestPlanet);
            if (surfaceG <= 0.01f) return 0f;

            float maxGravPct = MathHelper.Clamp(Settings.instance?.MaxGravityMultiplier ?? 0.9f, 0.01f, 0.9f);
            float gravityRatio = currentG / surfaceG;

            float shake = MathHelper.Clamp(gravityRatio / maxGravPct, 0f, 1f);
            return shake;
        }

        public double GetCurrentLowDeckMps(double t)
        {
            float speedPct = MathHelper.Clamp(Settings.instance?.GravitySpeedMultiplier ?? 1.0f, 0.1f, 1.0f);
            double targetLowDeck = 500.0 * speedPct;
            return MathHelper.Lerp(2500.0, targetLowDeck, t);
        }

        public double GetCurrentHighDeckMps(double t)
        {
            float speedPct = MathHelper.Clamp(Settings.instance?.GravitySpeedMultiplier ?? 1.0f, 0.1f, 1.0f);
            double targetHighDeck = 1500.0 * speedPct;
            double spaceMaxMps = Math.Max(targetHighDeck, (Settings.instance?.maxSpeed ?? (50000.0 / 60.0)) * 60.0);
            return MathHelper.Lerp(spaceMaxMps, targetHighDeck, t);
        }

        private long gravityTick = -1;
        private float gravityNow;
        private long planetTick = -20;
        private MyPlanet nearestPlanet;

        public float GridGravityNow()
        {
            if (grid?.mainGrid == null)
                return 0f;

            long now = WarpDriveSession.instance?.runtime ?? 0L;
            if (now != gravityTick)
            {
                gravityTick = now;
            float naturalGravityInterference;
                gravityNow = MyAPIGateway.Physics.CalculateNaturalGravityAt(grid.mainGrid.PositionComp.GetPosition(), out naturalGravityInterference).Length() / 9.806652f;
            }
            return gravityNow;
        }

        private MyPlanet NearestPlanet()
        {
            if (grid?.mainGrid == null)
                return null;

            long now = WarpDriveSession.instance?.runtime ?? 0L;
            if (now >= planetTick + 20 || now < planetTick || (nearestPlanet != null && nearestPlanet.MarkedForClose))
            {
                planetTick = now;
                nearestPlanet = null;
                Vector3D position = grid.mainGrid.PositionComp.GetPosition();
                double best = double.MaxValue;
                foreach (var planet in HyperspaceSystem.GetPlanets())
                {
                    if (planet == null || planet.MarkedForClose)
                        continue;
                    double surfaceDistance = Vector3D.Distance(position, planet.PositionComp.GetPosition()) - planet.AverageRadius;
                    if (surfaceDistance < best)
                    {
                        best = surfaceDistance;
                        nearestPlanet = planet;
                    }
                }
            }
            return nearestPlanet;
        }

        private void CheckGravityStateChange()
        {
            if (MyAPIGateway.Utilities.IsDedicated || sound == null)
                return;

            if (warpState != State.active)
            {
                wasInGravity = null;
                return;
            }

            bool inGravityNow = GridGravityNow() > 0.01f;

            if (wasInGravity == null)
            {
                wasInGravity = inGravityNow;
                return;
            }

            if (inGravityNow == wasInGravity.Value)
                return;

            wasInGravity = inGravityNow;

            sound.PlaySound(inGravityNow ? WarpSound.GravityGlideOn : WarpSound.GravityGlideOff, true);
        }

        private void UpdateHeatPower()
        {
            hasEnoughPower = true;

            try
            {
                Settings settings = Settings.instance;

                primaryFunctional = warpState != State.idle && IsDriveFunctional(primaryDrive);

                if (primaryFunctional && (WarpDriveSession.instance.runtime % 11 == 0 || primaryDrive.requiredPower == 0))
                {
                    float mass = GetShipMass();
                    primaryDrive.requiredPower = warpState == State.charging ? GetSpoolPower(primaryDrive, mass) : GetCruisePower(primaryDrive, mass, currentSpeedPt);
                }

                int hotDrives = 0;

                foreach (HashSet<WarpDrive> gridDrives in warpDrives.Values)
                {
                    foreach (WarpDrive drive in gridDrives)
                    {
                        if (drive == null || drive.block == null)
                            continue;

                        if (drive.requiredPower != 0 && !(primaryFunctional && drive == primaryDrive))
                            drive.requiredPower = 0;

                        if (drive.heat > 0f)
                            hotDrives++;
                    }
                }

                // give SIM some chance before drop warp if power check missed.
                if (primaryFunctional && MyAPIGateway.Multiplayer.IsServer && powerCheckTick++ > 20)
                {
                    powerCheckTick = 0;

                    if (!primaryDrive.hasPower)
                    {
                        if (currentSpeedPt > 90)
                        {
                            currentSpeedPt -= 90f;
                            double t = GetGravityInfluenceFactor();
                            double lowMps = GetCurrentLowDeckMps(t);
                            double highMps = GetCurrentHighDeckMps(t);
                            throttleRatio = MathHelper.Clamp((currentSpeedPt * 60.0 - lowMps) / Math.Max(1.0, highMps - lowMps), 0.0, 1.0);
                        }
                        else
                            hasEnoughPower = false;
                    }
                }
                
                float displayPower = primaryFunctional ? primaryDrive.requiredPower : 0f;

                heatGenerationRate = warpState == State.active && settings.heatGain > 0f
                    ? displayPower / (IsClassS(primaryDrive) ? heatPerMWDivisorS : isPrototech ? heatPerMWDivisorAPlus : heatPerMWDivisorB) * (float)Math.Pow(2.0, GridGravityNow() / 0.25) * settings.heatGain / 60f
                    : 0f;

                totalHeat = 0f;
                driveHeat = 0;

                if (hotDrives > 0 || heatGenerationRate > 0f)
                {
                    foreach (HashSet<WarpDrive> gridDrives in warpDrives.Values)
                    {
                        foreach (WarpDrive drive in gridDrives)
                        {
                            if (drive == null || drive.block == null)
                                continue;

                            if (drive.heat > 0f)
                                drive.heat = Math.Max(drive.heat - heatDissipationRate / hotDrives, 0f);

                            if (drive == primaryDrive && heatGenerationRate > 0f && drive.heat < heatCapacity)
                                drive.heat = Math.Min(drive.heat + heatGenerationRate, heatCapacity);

                            totalHeat += drive.heat;
                            driveHeat = Math.Max(driveHeat, (int)(drive.heat / GetHeatCapacity(drive, cachedActiveSinks, cachedActiveSmallSinks) * 100));
                        }
                    }
                }
            }
            catch { }
        }

        private const float cruisePowerMWPerKgKms = 0.00000432f;
        private const float cruiseSpeedFalloff = 49f;
        private const float smallFlatMassKg = 50000f;
        private const float smallBendHalfKg = 10000f;
        private const float capitalBreakEvenKg = 10000000f;
        private const float capitalFloorKg = 100000000f;
        private const float capitalFloorMultiplier = 0.6f;

        public static float GetSpoolPower(WarpDrive drive, float mass)
        {
            return GetDrivePower(drive, mass, 5f);
        }

        public static float GetCruisePower(WarpDrive drive, float mass, double speedPt)
        {
            return GetDrivePower(drive, mass, (float)(speedPt * 0.06));
        }

        public static float GetDrivePower(WarpDrive drive, float mass, float speedKms, bool hyperspace = false)
        {
            if (drive?.block == null)
                return 0f;

            speedKms = Math.Max(speedKms, 0f);
            float power;
            if (IsSmallDrive(drive))
            {
                float m = BilledMass(drive, mass);
                power = m * speedKms * cruisePowerMWPerKgKms / (1f + (speedKms - 1f) / cruiseSpeedFalloff) * (0.75f + m / 800000f);
            }
            else
            {
                power = Math.Max(mass, 0f) * speedKms * cruisePowerMWPerKgKms / (1f + (speedKms - 1f) / cruiseSpeedFalloff);
            }

            if (drive.isCapitalFSD)
                power *= CapitalMassMultiplier(mass);

            return power * (hyperspace ? (IsClassS(drive) ? 0.75f : 1f) : ClassPowerMultiplier(drive)) * (Settings.instance?.DrivePowerMultiplier ?? 1f);
        }

        public static float CapitalMassMultiplier(float mass)
        {
            if (mass <= 0f)
                return 1f;
            if (mass >= capitalFloorKg)
                return capitalFloorMultiplier;
            float ratio = capitalBreakEvenKg / mass;
            if (mass <= capitalBreakEvenKg)
                return 0.75f + 0.25f * ratio;

            float scale = (1f - capitalFloorMultiplier) / (1f - capitalBreakEvenKg / capitalFloorKg);
            return 1f - scale + scale * ratio;
        }

        public static float ClassPowerMultiplier(WarpDrive drive)
        {
            if (IsClassS(drive))
                return 0.6f;
            if (drive?.supportsHyperspace == true)
                return 0.8f;
            return 1f;
        }

        public static float BilledMass(WarpDrive drive, float mass)
        {
            if (!IsSmallDrive(drive))
                return Math.Max(mass, 0f);
            if (mass >= smallFlatMassKg + smallBendHalfKg)
                return mass;
            if (mass <= smallFlatMassKg - smallBendHalfKg)
                return smallFlatMassKg;

            float d = mass - smallFlatMassKg + smallBendHalfKg;
            return smallFlatMassKg + d * d / (4f * smallBendHalfKg);
        }

        private float GetHeatCapacity(WarpDrive drive, int sinks, int smallSinks)
        {
            float capacityPerSink = Settings.instance?.HeatSinkCapacityBonus ?? 80f;
            bool small = IsSmallDrive(drive);

            return Math.Max(0f, (IsClassS(drive) || drive?.isCapitalFSD == true ? (small ? 80f : 400f) : IsPrototech(drive) ? (small ? 70f : 350f) : drive?.supportsHyperspace == true ? (small ? 60f : 300f) : (small ? 50f : 250f)) * (Settings.instance?.maxHeat ?? 1f)
                + (sinks - smallSinks) * capacityPerSink + smallSinks * capacityPerSink * 0.2f);
        }

        private void UpdateHeatStats(bool apply)
        {
            cachedActiveSinks = grid.CountActiveSinks(out cachedActiveSmallSinks, apply);
            heatCapacity = GetHeatCapacity(primaryDrive, cachedActiveSinks, cachedActiveSmallSinks);

            float driveCooling = 0f;
            foreach (HashSet<WarpDrive> gridDrives in warpDrives.Values)
            {
                foreach (WarpDrive drive in gridDrives)
                    driveCooling = Math.Max(driveCooling, IsSmallDrive(drive) ? 0.2f : 1f);
            }

            heatDissipationRate = (cachedActiveSinks - cachedActiveSmallSinks + cachedActiveSmallSinks * 0.2f) * Settings.instance.HeatSinkDissipation
                + Settings.instance.heatDissipationDrive * driveCooling;
        }

        public void HeatInfo(WarpDrive drive, out float capacity, out float breakEvenPower)
        {   // Terminal UI info
            WarpDrive shownDrive = warpState == State.idle ? drive : primaryDrive;

            if (isSleeping && grid != null)
                UpdateHeatStats(false);

            capacity = GetHeatCapacity(shownDrive, cachedActiveSinks, cachedActiveSmallSinks);
            breakEvenPower = Settings.instance.heatGain > 0f
                ? heatDissipationRate * 60f * (IsClassS(shownDrive) ? heatPerMWDivisorS : IsPrototech(shownDrive) ? heatPerMWDivisorAPlus : heatPerMWDivisorB) / Settings.instance.heatGain
                : 0f;
        }

        private void PlayParticleEffect()
        {
            if (grid.mainGrid == null)
                return;
                
            gridMatrix = grid.FindWorldMatrix(controlSeat);

            if (effect != null)
            {
                effect.Play();
                return;
            }

            MatrixD fromDir = MatrixD.CreateFromDir(-gridMatrix.Forward);
            Vector3D origin = grid.mainGrid.PositionComp.WorldAABB.Center;
            fromDir.Translation = effectPosition;

            MyParticlesManager.TryCreateParticleEffect("WarpStart", ref fromDir, ref origin, uint.MaxValue, out effect);

            if (effect != null)
            {
                BoundingBox localBox = ((IMyCubeGrid)grid.mainGrid).LocalAABB;
                effect.UserScale = Math.Max(localBox.Width, localBox.Height) / (grid.mainGrid.GridSizeEnum == MyCubeSize.Large ? 60 : 30);
            }
        }

        private Vector3D effectPosition => grid.mainGrid.PositionComp.WorldAABB.Center + gridMatrix.Forward * grid.mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax() * 2.0;

        private void UpdateParticleEffect()
        {
            if (effect == null || effect.IsStopped || grid.mainGrid == null)
                return;

            Vector3D origin = effectPosition;
            effect.SetTranslation(ref origin);
        }

        private void StopExitEffect()
        {
            if (exitEffect == null)
                return;

            exitEffect.StopEmitting(10f);
            exitEffect = null;
        }

        private void StopParticleEffect(bool instantly = false)
        {
            if (effect == null)
                return;

            if (instantly)
                effect.Stop();
            else
                effect.StopEmitting(10f);

                effect = null;
        }

        public float GetShipMass()
        {
            float baseMass = 0f;
            float physicalMass = 0f;
            float mass = grid?.mainGrid?.GetCurrentMass(out baseMass, out physicalMass, GridLinkTypeEnum.Physical) ?? 0f;

            return mass > 0f ? mass : 1f;
        }

        private void OnSystemInvalidated(GridSystem system)
        {
            StopExitEffect();

            if (warpState != State.idle)
            {
                if (MyAPIGateway.Multiplayer.IsServer)
                    SendMessage(warnConnectionHUD);

                Dewarp(warpState == State.active);
            }

            GyroNerfer(false);

            if (!MyAPIGateway.Utilities.IsDedicated && loopSound != null)
                loopSound.StopSound(true);
            if (!MyAPIGateway.Utilities.IsDedicated)
                spoolSound?.StopSound(true);
                spoolSoundStarted = false;
                cruiseRampStarted = false;

            hyperspace?.Close();
            capitalFSD?.Close();

            OnSystemInvalidatedAction?.Invoke(this);
            OnSystemInvalidatedAction = null;
        }

        public void SendMessage(string msg, float seconds = 5, string font = "Red", long playerID = 0L, HudRoute route = HudRoute.Server)
        {
            HudEvents.Post(grid?.mainGrid?.EntityId ?? 0L, playerID, msg, HudEvents.Classify(msg, font), route, seconds);
        }

        private void OnDriveAdded(IMyCubeBlock block)
        {
            WarpDrive drive = block.GameLogic.GetAs<WarpDrive>();
            WarpSystem other = drive.warpSystem;
            HashSet<WarpDrive> gridDrives;

            if (other != null && other != this)
            {
                if (other.warpState != State.idle && (warpState == State.idle || other.grid.blockCount > grid.blockCount))
                {
                    WarpSystemMerge(this, other);
                    return;
                }

                WarpSystemMerge(other, this);
            }

            drive.SetWarpSystem(this);

            if (!warpDrives.TryGetValue(block.CubeGrid, out gridDrives))
                gridDrives = new HashSet<WarpDrive>();

            if (gridDrives.Add(drive))
                totalHeat += drive.heat;
                warpDrives[block.CubeGrid] = gridDrives;

            if (drive != null)
            {
                if (drive.isCapitalFSD && capitalFSD == null)
                    capitalFSD = new CapitalFSD(drive);
                else if (drive.supportsHyperspace && hyperspace == null)
                    hyperspace = new HyperspaceSystem(drive, grid);
            }

            Wake();
        }

        private static void WarpSystemMerge(WarpSystem from, WarpSystem to)
        {
            foreach (IMyPlayer player in from.playersInWarpList)
            {
                if (!to.playersInWarpList.Contains(player))
                    to.playersInWarpList.Add(player);
            }

            foreach (KeyValuePair<long, float> snapshot in from.playerOxygenSnapshot)
                to.playerOxygenSnapshot[snapshot.Key] = snapshot.Value;

            if (from.warpState != State.idle)
                from.Dewarp();

            from.grid.Invalidate();
        }

        private void OnDriveRemoved(IMyCubeBlock block)
        {
            WarpDrive drive = block.GameLogic.GetAs<WarpDrive>();
            HashSet<WarpDrive> gridDrives;

            if (warpDrives.TryGetValue(block.CubeGrid, out gridDrives))
            {
                if (gridDrives.Remove(drive))
                    totalHeat = Math.Max(totalHeat - drive.heat, 0f);

                if (gridDrives.Count > 0)
                    warpDrives[block.CubeGrid] = gridDrives;
                else
                    warpDrives.Remove(block.CubeGrid);
            }

            Wake();

            if (drive != null)
            {
                if (capitalFSD != null && capitalFSD.hostDrive == drive)
                {
                    capitalFSD.Close();
                    capitalFSD = null;
                }
                if (hyperspace != null && hyperspace.hostDrive == drive)
                {
                    hyperspace.Close();
                    hyperspace = null;
                }

                if (capitalFSD == null)
                {
                    foreach (var set in warpDrives.Values)
                    {
                        var capCandidate = set.FirstOrDefault(d => d != null && d.isCapitalFSD);
                        if (capCandidate != null)
                        {
                            capitalFSD = new CapitalFSD(capCandidate);
                            break;
                        }
                    }
                }
                if (hyperspace == null)
                {
                    foreach (var set in warpDrives.Values)
                    {
                        var hsCandidate = set.FirstOrDefault(d => d != null && d.supportsHyperspace);
                        if (hsCandidate != null)
                        {
                            hyperspace = new HyperspaceSystem(hsCandidate, grid);
                            break;
                        }
                    }
                }
            }

            if (drive != null && drive == primaryDrive)
            {
                if (warpState != State.idle)
                {
                    if (MyAPIGateway.Multiplayer.IsServer)
                        SendMessage(warnDamagedHUD);

                    Dewarp();
                }

                primaryDrive = null;
            }
        }

        public override bool Equals(object obj)
        {
            var system = obj as WarpSystem;
            return system != null && id == system.id;
        }

        public override int GetHashCode()
        {
            return 2108858624 + id.GetHashCode();
        }

        public enum State
        {
            idle, charging, active
        }
    }

    public static class CruiseStreakFx
    {
        private const int maxStreaks = 90;
        private static readonly MyStringId Material = MyStringId.GetOrCompute("WeaponLaser");
        private static readonly Vector4 Blue = new Vector4(0.35f, 0.6f, 1f, 1f) * 2.5f;

        private struct Streak
        {
            public double radius;
            public double angle;
            public double z;
            public double speed;
            public float length;
        }

        private static readonly Streak[] Streaks = new Streak[maxStreaks];
        private static readonly Random random = new Random(91);
        private static bool seeded;
        private static long lastGrid;

        public static void Update(MyCubeGrid mainGrid, MatrixD shipMatrix, float speedFraction)
        {
            if (mainGrid == null || !HudSettings.Current.Effects || !IsLocalPilotAboard(mainGrid) || !LocalView.isOnboardCamera)
                return;

            if (!seeded || lastGrid != mainGrid.EntityId)
            {
                for (int i = 0; i < maxStreaks; i++)
                    Respawn(i, random.NextDouble());
                seeded = true;
                lastGrid = mainGrid.EntityId;
            }

            float f = MathHelper.Clamp(speedFraction, 0f, 1f);
            double shipRadius = mainGrid.PositionComp.WorldVolume.Radius;
            double innerRadius = shipRadius * 1.2 + 20.0;
            double band = shipRadius * 3.0 + 250.0;
            double ahead = shipRadius + 600.0;
            double behind = shipRadius + 400.0;
            double span = ahead + behind;

            double rush = (120.0 + 2200.0 * f) / 60.0 / span;
            int count = (int)(25 + (maxStreaks - 25) * f);
            float length = 12f + 130f * f;
            float thickness = 0.9f + 1.6f * f;

            Vector3D center = mainGrid.PositionComp.WorldAABB.Center;
            Vector3D forward = shipMatrix.Forward;
            Vector3D right = shipMatrix.Right;
            Vector3D up = shipMatrix.Up;
            Vector3 back = -(Vector3)forward;

            for (int i = 0; i < maxStreaks; i++)
            {
                Streaks[i].z -= rush * Streaks[i].speed;
                if (Streaks[i].z < 0.0)
                    Respawn(i, 1.0);

                if (i >= count)
                    continue;

                double u = Streaks[i].z;
                float alpha = (float)Math.Sin(Math.PI * u) * (0.6f + 0.4f * f);
                if (alpha <= 0.01f)
                    continue;

                double r = innerRadius + band * Streaks[i].radius;
                Vector3D position = center
                    + forward * (u * span - behind)
                    + right * (Math.Cos(Streaks[i].angle) * r)
                    + up * (Math.Sin(Streaks[i].angle) * r);

                MyTransparentGeometry.AddLineBillboard(Material, Blue * alpha, position, back, length * Streaks[i].length, thickness,
                    MyBillboard.BlendTypeEnum.AdditiveBottom);
            }
        }

        private static void Respawn(int i, double z)
        {
            Streaks[i].radius = Math.Sqrt(random.NextDouble());
            Streaks[i].angle = random.NextDouble() * Math.PI * 2.0;
            Streaks[i].z = z;
            Streaks[i].speed = 0.7 + 0.6 * random.NextDouble();
            Streaks[i].length = 0.6f + 0.8f * (float)random.NextDouble();
        }

        private static bool IsLocalPilotAboard(MyCubeGrid mainGrid)
        {
            var seat = MyAPIGateway.Session?.ControlledObject as IMyCubeBlock;
            if (seat == null || seat.CubeGrid == null)
                return false;

            return seat.CubeGrid == mainGrid || MyAPIGateway.GridGroups.HasConnection(seat.CubeGrid, mainGrid, GridLinkTypeEnum.Logical);
        }
    }

    public static class CruiseTrailRelay
    {
        public const double rangeMeters = 1000000.0;

        private class Remote
        {
            public Vector3D Position;
            public Vector3D Forward;
            public double speedPt;
            public bool small;
            public long receivedTick;
        }

        private static readonly Dictionary<long, Remote> Remotes = new Dictionary<long, Remote>();
        private static readonly List<long> Stale = new List<long>();
        private static readonly List<CruiseTrailEntry> Cruising = new List<CruiseTrailEntry>();
        private static readonly List<IMyPlayer> Players = new List<IMyPlayer>();
        private static readonly List<CruiseTrailEntry> Near = new List<CruiseTrailEntry>();

        public static void ServerUpdate(List<WarpSystem> systems, long runtime)
        {
            if (!MyAPIGateway.Multiplayer.MultiplayerActive || !MyAPIGateway.Multiplayer.IsServer || runtime % 20 != 0)
                return;

            Cruising.Clear();
            for (int i = 0; i < systems.Count; i++)
            {
                Vector3D position, forward;
                double speedPt;
                bool small;
                long id;
                if (systems[i].TryGetTrailState(out id, out position, out forward, out speedPt, out small))
                {
                    Cruising.Add(new CruiseTrailEntry
                    {
                        entityId = id,
                        Position = position,
                        Forward = forward,
                        speedPt = (float)speedPt,
                        small = small
                    });
                }
            }

            if (Cruising.Count == 0)
                return;

            Players.Clear();
            MyAPIGateway.Players.GetPlayers(Players);
            ulong self = MyAPIGateway.Multiplayer.MyId;

            for (int p = 0; p < Players.Count; p++)
            {
                IMyPlayer player = Players[p];
                if (player == null || player.IsBot || player.SteamUserId == self)
                    continue;

                Vector3D at = player.GetPosition();
                Near.Clear();
                for (int i = 0; i < Cruising.Count; i++)
                {
                    if (Vector3D.DistanceSquared(at, Cruising[i].Position) <= rangeMeters * rangeMeters)
                        Near.Add(Cruising[i]);
                }

                if (Near.Count == 0)
                    continue;

                byte[] data = MyAPIGateway.Utilities.SerializeToBinary(new CruiseTrailMessage { Ships = Near });
                MyAPIGateway.Multiplayer.SendMessageTo(WarpDriveSession.cruiseTrailPacket, data, player.SteamUserId);
            }
        }

        public static void Receive(byte[] data, long runtime)
        {
            CruiseTrailMessage msg;
            try
            {
                msg = MyAPIGateway.Utilities.SerializeFromBinary<CruiseTrailMessage>(data);
            }
            catch (Exception)
            {
                return;
            }

            if (msg?.Ships == null)
                return;

            for (int i = 0; i < msg.Ships.Count; i++)
            {
                CruiseTrailEntry e = msg.Ships[i];
                Remote r;
                if (!Remotes.TryGetValue(e.entityId, out r))
                {
                    r = new Remote();
                    Remotes[e.entityId] = r;
                }

                r.Position = e.Position;
                r.Forward = e.Forward;
                r.speedPt = e.speedPt;
                r.small = e.small;
                r.receivedTick = runtime;
            }
        }

        public static void Draw(long runtime)
        {
            if (Remotes.Count == 0)
                return;

            Stale.Clear();
            foreach (var pair in Remotes)
            {
                Remote r = pair.Value;
                long age = runtime - r.receivedTick;
                if (age > 60)
                {
                    Stale.Add(pair.Key);
                    continue;
                }

                if (MyAPIGateway.Entities.GetEntityById(pair.Key) != null)
                    continue;

                Vector3D position = r.Position + r.Forward * (r.speedPt * Math.Max(0L, age));
                WarpSystem.DrawTrail(position, r.Forward, r.speedPt, r.small);
            }

            for (int i = 0; i < Stale.Count; i++)
                Remotes.Remove(Stale[i]);
        }

        public static void Clear()
        {
            Remotes.Clear();
            Cruising.Clear();
            Players.Clear();
            Near.Clear();
        }
    }
}
