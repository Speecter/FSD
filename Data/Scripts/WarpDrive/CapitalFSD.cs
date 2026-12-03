using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ProtoBuf;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;

namespace WarpDriveMod
{
    public class CapitalFSD : IHyperdictionVictim, IFleetJumpDrive
    {
        public enum CapState
        {
            idle,
            charging,
            holdingCharge,
            engageRiser,
            jumpIn,
            transit,
            jumpOut
        }

        public const float jumpInSeconds = 14.0f;
        public const float jumpInWipeDelaySeconds = 2.0f;
        public const float jumpOutSeconds = 18.0f;
        public const float jumpOutWipeDelaySeconds = 2.0f;
        public const float jumpOutWipeDurationSeconds = 14.0f;
        public const float alignmentToleranceDeg = 5.0f;
        public const float alignmentBreakDeg = 6.5f;

        public const double hardMaxCapitalJumpDistance = 40000000.0;

        private CapState currentState = CapState.idle;
        public CapState state
        {
            get { return currentState; }
            private set
            {
                if (currentState == value)
                    return;
                currentState = value;
                stateDirty = true;
            }
        }

        private bool stateDirty;
        private bool applyingServerState;
        private bool emergencyDropped;
        private bool canTransition { get { return isAuthorityMachine || applyingServerState; } }
        private MatrixD AlignFrom, AlignTo;
        public WarpDrive hostDrive { get; private set; }
        public GridSystem gridSystem { get; private set; }

        public float jumpDistanceRatio
        {
            get { return hostDrive != null ? hostDrive.rangeRatio : 1f; }
            set { if (hostDrive != null) hostDrive.rangeRatio = value; }
        }
        public HyperspaceSystem.JumpMode mode { get; set; } = HyperspaceSystem.JumpMode.manualDistance;
        public string selectedGpsName { get; set; } = string.Empty;
        public Vector3D? SelectedGpsCoords { get; set; } = null;

        public long fleetLeaderGridId { get; set; }
        public bool isFleetHolding { get; private set; }
        private int fleetStaggerTicks;
        public bool fleetChargeDone { get { return state == CapState.charging && stateTotalTicks > 0 && stateElapsedTicks >= stateTotalTicks; } }

        public Vector3D JumpOrigin { get; private set; }
        public Vector3D JumpDestination { get; private set; }
        public Vector3D JumpDirection { get; private set; }
        public MatrixD JumpOrientation { get; private set; } = MatrixD.Identity;
        public double jumpDistance { get; private set; }
        public float transitDuration { get; private set; }
        public double currentTransitSpeed { get; private set; }

        private long stateElapsedTicks = 0;
        private long stateTotalTicks = 0;

        public long triggeringPlayerId { get; private set; }

        public float stateSecondsLeft { get { return stateTotalTicks > 0 ? Math.Max(0f, (stateTotalTicks - stateElapsedTicks) / 60f) : 0f; } }
        public float stateProgress { get { return stateTotalTicks > 0 ? MathHelper.Clamp((float)stateElapsedTicks / stateTotalTicks, 0f, 1f) : 0f; } }

        public float transitShakeMagnitude
        {
            get
            {
                float shake = 1.0f;
                if (hyperdiction != null)
                    shake = Math.Max(shake, hyperdiction.ShakeAt(hyperdiction.elapsedTicks));
                return shake;
            }
        }

        public float transitDistanceProgress
        {
            get
            {
                if (state != CapState.transit || stateTotalTicks <= 0)
                    return state == CapState.jumpOut ? 1f : 0f;

                float progress;
                double speed;
                HyperspaceSystem.CalculateTransitProgress(stateElapsedTicks / 60.0, stateTotalTicks / 60.0, jumpDistance, out progress, out speed, HyperspaceSystem.transitAccelSeconds, 0.0);
                return progress;
            }
        }

        public bool TryGetAlignTarget(IMyShipController cockpit, out Vector3D dir)
        {
            dir = Vector3D.Zero;
            if (cockpit == null)
                return false;

            if (mode == HyperspaceSystem.JumpMode.gpsWaypoint && SelectedGpsCoords.HasValue)
                dir = SelectedGpsCoords.Value - cockpit.WorldMatrix.Translation;
            else if (JumpDirection.LengthSquared() > 0.001)
                dir = JumpDirection;
            else
                dir = cockpit.WorldMatrix.Forward;

            if (dir.LengthSquared() < 1e-9)
                return false;

            dir.Normalize();
            return true;
        }

        private MyEntity3DSoundEmitter localEmitter;
        private MyEntity3DSoundEmitter transitSound;
        private bool spectatorHidden = false;
        private MyParticleEffect wormholeCloudParticle;
        private MyParticleEffect wormholeFlashParticle;
        private HyperspaceSystem.HyperTunnel tunnelParticle;

        private readonly List<IMyPlayer> PlayersInTransit = new List<IMyPlayer>();

        public HyperdictionSequence hyperdiction { get; private set; }
        private MyEntity3DSoundEmitter hyperdictionSound;
        private long catchRemainingTicks = 0;
        private bool hyperdictionAftermath = false;

        public MyCubeGrid hyperdictionGrid { get { return gridSystem?.mainGrid; } }
        public bool canBeHyperdicted { get { return state == CapState.transit && hyperdiction == null && gridSystem?.mainGrid != null && !gridSystem.mainGrid.MarkedForClose; } }

        public struct BlockWipeData
        {
            public IMySlimBlock block;
            public double triggerTravel;
        }

        public class WipeSession
        {
            public List<BlockWipeData> BlocksToHide = new List<BlockWipeData>();
            public List<BlockWipeData> BlocksToReveal = new List<BlockWipeData>();
            public HashSet<IMySlimBlock> HiddenBlocks = new HashSet<IMySlimBlock>();
            public HashSet<IMyCubeBlock> HiddenFatBlocks = new HashSet<IMyCubeBlock>();
            public Vector3D PlaneOrigin;
            public Vector3D PlaneNormal;
            public double crossRadius;
            public double stepDistance;
            public Vector3D EntryWormholePos;
            public Vector3D ExitWormholePos;
            public double accumulatedTravel;
        }

        private WipeSession currentWipe = null;
        private bool destWarnTriggered = false;
        private bool destPrejumpTriggered = false;

        private readonly List<IMyCubeGrid> CachedPhysicalGrids = new List<IMyCubeGrid>();

        private readonly List<IMySlimBlock> TransitRevealBlocks = new List<IMySlimBlock>();
        private int transitRevealIndex = 0;
        private int transitRevealPerTick = 0;
        private bool isTransitRevealActive = false;

        private bool entryPreview;
        private bool entryCrossed;
        private bool exitBridge;
        private const int transitRevealTicks = 90;

        private bool checkedObstacle25 = false;
        private bool checkedObstacle50 = false;
        private bool checkedObstacle90 = false;

        internal readonly HyperdriveSystem core;

        public CapitalFSD(WarpDrive drive)
        {
            hostDrive = drive;
            core = new HyperdriveSystem(this);
            EnsureGridSystem();

            WarpDriveSession.instance?.CapitalFSDSystems.Add(this);

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                var cubeGrid = hostDrive?.block?.CubeGrid as MyCubeGrid;
                if (cubeGrid != null)
                {
                    localEmitter = new MyEntity3DSoundEmitter(cubeGrid)
                    {
                        CanPlayLoopSounds = true
                    };
                }
            }
        }

        private void EnsureGridSystem()
        {
            if (gridSystem == null || gridSystem.mainGrid == null || gridSystem.mainGrid.MarkedForClose)
            {
                if (hostDrive?.warpSystem?.grid != null && !hostDrive.warpSystem.grid.mainGrid.MarkedForClose)
                {
                    gridSystem = hostDrive.warpSystem.grid;
                }
                else
                {
                    var grid = hostDrive?.block?.CubeGrid as MyCubeGrid;
                    if (grid != null && !grid.MarkedForClose)
                    {
                        gridSystem = new GridSystem(grid);
                    }
                }
            }
        }

        public void Close()
        {
            hostDrive?.warpSystem?.WatchOccupants(false);
            hostDrive?.warpSystem?.GyroNerfer(false);
            HyperspaceSunManager.instance.ReleaseSuppression(this, true);
            WarpDriveSession.instance?.CapitalFSDSystems.Remove(this);

            if (state != CapState.idle)
            {
                AbortJump("CAPITAL FS DRIVE CLOSED");
            }
            PlayersInTransit.Clear();
            StopAllSounds();
            StopParticles();
            RestoreAllBlocksVisibility();
            hostDrive?.RestoreAfterWipe();
            CachedPhysicalGrids.Clear();
        }

        public double GetMaxJumpDistance()
        {
            return MathHelper.Clamp(hostDrive?.ChargedRange() ?? 0.0, HyperspaceSystem.minJumpDistance, hardMaxCapitalJumpDistance);
        }

        public double GetCurrentManualDistance()
        {
            return HyperspaceSystem.minJumpDistance + ((hostDrive?.MaxJumpRange() ?? hardMaxCapitalJumpDistance) - HyperspaceSystem.minJumpDistance) * MathHelper.Clamp(jumpDistanceRatio, 0f, 1f);
        }

        public void SendNotification(string text, float seconds = 4f, string color = "White")
        {
            SendMessage(text, seconds, color, triggeringPlayerId);
        }

        public void SendMessage(string msg, float seconds, string font, long playerId)
        {
            if (string.IsNullOrEmpty(msg))
                return;

            HudEvents.PostDrive(gridSystem?.mainGrid?.EntityId ?? 0L, playerId, msg, HudEvents.Classify(msg, font), seconds);
        }

        public double clearanceMinReach { get { return 6000.0; } }

        public bool isFleetJump
        {
            get
            {
                var mainGrid = gridSystem?.mainGrid;
                return (mainGrid != null && FleetJumpSystem.IsGridInFleet(mainGrid.EntityId)) || isFleetHolding || fleetStaggerTicks > 0 || fleetLeaderGridId != 0L;
            }
        }

        public void TriggerJump(long playerId)
        {
            if (state == CapState.idle)
            {
                if (hostDrive?.warpSystem != null && hostDrive.warpSystem.StopOtherDriveMode(this, playerId))
                    return;

                StartCharging(playerId);
            }
            else if (state == CapState.charging || state == CapState.holdingCharge || state == CapState.engageRiser)
            {
                if (GetShipController() != null && HyperspaceSystem.SeatOf(gridSystem, playerId) != GetShipController() && hostDrive?.warpSystem != null)
                {
                    SendNotification(hostDrive.warpSystem.warnDriveInUseHUD, 3f, "Red");
                    return;
                }

                AbortJump("FS DRIVE SPOOLING DOWN - JUMP CANCELLED");
            }
        }

        public bool CanInitiateJump(long playerId, bool checkAlignment)
        {
            triggeringPlayerId = playerId;
            EnsureGridSystem();
            return core.CanInitiateJump(playerId);
        }

        public void StartCharging(long playerId = 0L)
        {
            if (!canTransition) return;

            if (state != CapState.idle) return;

            hostDrive?.MWhPerKm(true);
            if (!CanInitiateJump(playerId, false)) return;

            var mainGrid = gridSystem.mainGrid;
            JumpOrigin = core.TargetOrigin;
            JumpDestination = core.TargetDestination;
            JumpDirection = core.TargetDirection;
            jumpDistance = core.targetDistance;
            JumpOrientation = mainGrid.WorldMatrix.GetOrientation();

            if (core.targetClearance)
                SendNotification(core.Text(JumpText.clearance), 4f, "White");

            double shipRadius = mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax();
            HyperspaceSystem.RegisterClaim(mainGrid.EntityId, JumpDestination, 500.0 + shipRadius, 0L);

            transitDuration = HyperspaceSystem.CalculateJourneyTime(jumpDistance);

            emergencyDropped = false;
            stateElapsedTicks = 0;
            core.ResetWatch();
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;
            stateTotalTicks = 0;

            if (mode == HyperspaceSystem.JumpMode.gpsWaypoint)
            {
            state = CapState.holdingCharge;
            SendNotification("ALIGN WITH TARGET TO INITIATE CHARGE", 4f, "Red");
        }
            else
            {
                BeginCharge();
            }
        }

        private void BeginCharge()
        {
            if (!canTransition) return;

            state = CapState.charging;
            stateElapsedTicks = 0;
            stateTotalTicks = (long)(48.0f * 60f);
            PlayLocalSound("fsd_cap_charge");
            SendNotification("CAPITAL CLASS FS DRIVE CHARGING (48s)...", 5f, "White");
        }

        private void BroadcastState()
        {
            stateDirty = false;
            if (!MyAPIGateway.Multiplayer.IsServer || !MyAPIGateway.Multiplayer.MultiplayerActive || hostDrive?.block == null)
                return;

            var msg = new HyperspaceStateMessage
            {
                entityId = hostDrive.block.EntityId,
                capital = true,
                state = (int)state,
                emergency = emergencyDropped,
                mode = (int)mode,
                jumpDistanceRatio = jumpDistanceRatio,
                hasGpsCoords = SelectedGpsCoords.HasValue,
                GpsCoords = SelectedGpsCoords ?? Vector3D.Zero,
                gpsName = selectedGpsName ?? string.Empty,
                Origin = JumpOrigin,
                Destination = JumpDestination,
                Direction = JumpDirection,
                distance = jumpDistance,
                OrientationForward = JumpOrientation.Forward,
                OrientationUp = JumpOrientation.Up,
                fleetLeaderGridId = fleetLeaderGridId,
                fleetHolding = isFleetHolding,
                triggeringPlayerId = triggeringPlayerId,
                elapsedTicks = stateElapsedTicks,
                totalTicks = stateTotalTicks,
                transitDuration = transitDuration,
                AlignFromForward = AlignFrom.Forward,
                AlignFromUp = AlignFrom.Up
            };
            MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.hyperspaceStatePacket, MyAPIGateway.Utilities.SerializeToBinary(msg));
        }

        public void ApplyServerState(HyperspaceStateMessage msg)
        {
            if (msg == null || isAuthorityMachine)
                return;

            applyingServerState = true;
            try
            {
                mode = (HyperspaceSystem.JumpMode)msg.mode;
                jumpDistanceRatio = msg.jumpDistanceRatio;
                SelectedGpsCoords = msg.hasGpsCoords ? (Vector3D?)msg.GpsCoords : null;
                selectedGpsName = msg.gpsName ?? string.Empty;
                triggeringPlayerId = msg.triggeringPlayerId;
                JumpOrigin = msg.Origin;
                JumpDestination = msg.Destination;
                JumpDirection = msg.Direction;
                jumpDistance = msg.distance;
                transitDuration = msg.transitDuration;
                if (msg.OrientationForward.LengthSquared() > 0.5 && msg.OrientationUp.LengthSquared() > 0.5)
                    AlignTo = MatrixD.CreateWorld(Vector3D.Zero, msg.OrientationForward, msg.OrientationUp);
                if (msg.AlignFromForward.LengthSquared() > 0.5 && msg.AlignFromUp.LengthSquared() > 0.5)
                    AlignFrom = MatrixD.CreateWorld(Vector3D.Zero, msg.AlignFromForward, msg.AlignFromUp);

                fleetLeaderGridId = msg.fleetLeaderGridId;
                isFleetHolding = msg.fleetHolding;

                var target = (CapState)msg.state;
                if (target != state)
                {
                    switch (target)
                    {
                        case CapState.holdingCharge:
                            if (state == CapState.idle)
                                SendNotification("ALIGN WITH TARGET TO INITIATE CHARGE", 4f, "Red");
                            else
                            {
                                StopLocalSound();
                                PlayLocalSound("spool_down");
                            }
                            break;
                        case CapState.charging:
                            PlayLocalSound("fsd_cap_charge");
                            break;
                        case CapState.engageRiser:
                            StartEngageRiser();
                            break;
                        case CapState.jumpIn:
                            StartJumpIn();
                            break;
                        case CapState.transit:
                            StartTransit();
                            break;
                        case CapState.jumpOut:
                            StartJumpOut();
                            break;
                        case CapState.idle:
                            if (msg.emergency && state != CapState.idle)
                                EmergencyDrop(string.Empty);
                            else if (state == CapState.jumpOut)
                                FinishJump();
                            else
                                AbortJump(string.Empty);
                            break;
                    }
                }

                JumpOrigin = msg.Origin;
                JumpDestination = msg.Destination;
                JumpDirection = msg.Direction;
                jumpDistance = msg.distance;
                JumpOrientation = AlignTo;
                state = target;
                stateElapsedTicks = msg.elapsedTicks;
                stateTotalTicks = msg.totalTicks;
            }
            finally
            {
                applyingServerState = false;
                stateDirty = false;
            }
        }

        public void Update()
        {
            EnsureGridSystem();

            if (stateDirty)
                BroadcastState();

            if (core.BlackoutEnded())
                SendNotification("POWER RESTORED", 3f, "White");

            if (state == CapState.idle) return;

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null || mainGrid.MarkedForClose)
            {
                AbortJump("GRID INVALID");
                return;
            }

            stateElapsedTicks++;

            switch (state)
            {
                case CapState.charging:
                    UpdateChargingTick();
                    break;

                case CapState.holdingCharge:
                    UpdateHoldingChargeTick();
                    break;

                case CapState.engageRiser:
                    UpdateEngageRiserTick();
                    break;

                case CapState.jumpIn:
                    hostDrive?.warpSystem?.HoldOccupantAir();
                    UpdateJumpInTick();
                    break;

                case CapState.transit:
                    hostDrive?.warpSystem?.HoldOccupantAir();
                    UpdateTransitTick();
                    break;

                case CapState.jumpOut:
                    hostDrive?.warpSystem?.HoldOccupantAir();
                    UpdateJumpOutTick();
                    break;
            }
        }

        private void UpdateChargingTick()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) { AbortJump("GRID INVALID"); return; }

            string hazard = core.Hazard(JumpPhase.charge, stateElapsedTicks);
            if (hazard != null)
            {
                AbortJump(hazard);
                return;
            }

            var cockpit = this.cockpit;
            bool inFleet = isFleetJump;

            if (isFleetHolding)
                FleetJumpSystem.UpdateFleetDroneAutoSteer(this);

            if (mode == HyperspaceSystem.JumpMode.gpsWaypoint && SelectedGpsCoords.HasValue && cockpit != null && !inFleet)
            {
                JumpDirection = Vector3D.Normalize(SelectedGpsCoords.Value - cockpit.WorldMatrix.Translation);
            }

            if (mode == HyperspaceSystem.JumpMode.manualDistance && cockpit != null && !inFleet)
            {
                JumpDirection = cockpit.WorldMatrix.Forward;
                JumpDestination = mainGrid.PositionComp.GetPosition() + JumpDirection * jumpDistance;

                if (stateElapsedTicks % 60 == 0 && stateElapsedTicks > 0)
                {
                    string blocked = core.PlanetAbort(mainGrid.PositionComp.GetPosition(), JumpDestination);
                    if (blocked != null)
                    {
                        AbortJump(blocked);
                        return;
                    }
                }
            }

            if (cockpit == null) return;
            Vector3D targetDir = Vector3D.Zero;
            if (mode == HyperspaceSystem.JumpMode.gpsWaypoint && SelectedGpsCoords.HasValue && !inFleet)
            {
                targetDir = Vector3D.Normalize(SelectedGpsCoords.Value - cockpit.WorldMatrix.Translation);
            }
            else
            {
                targetDir = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : cockpit.WorldMatrix.Forward;
            }

            double deviation = HyperdriveSystem.AngleTo(cockpit, targetDir);

            if (deviation > alignmentBreakDeg && canTransition && !inFleet)
            {
                StopLocalSound();
                PlayLocalSound("spool_down");
                core.Fizzle(triggeringPlayerId);
                SendNotification("ALIGNMENT LOST - CHARGE COLLAPSED", 4f, "Red");
                state = CapState.holdingCharge;
                stateElapsedTicks = 0;
                stateTotalTicks = 0;
                return;
            }

            if (stateElapsedTicks >= stateTotalTicks && canTransition)
            {
                if (isFleetHolding)
                    return;

                if (fleetStaggerTicks > 0)
                {
                    fleetStaggerTicks--;
                    return;
                }

                AlignFrom = gridSystem.mainGrid.WorldMatrix.GetOrientation();
                AlignTo = mode == HyperspaceSystem.JumpMode.gpsWaypoint || inFleet ? HyperspaceSystem.AlignedOrientation(gridSystem.mainGrid.WorldMatrix, cockpit.WorldMatrix, targetDir, inFleet ? (Vector3D?)JumpOrientation.Up : null) : AlignFrom;
                StartEngageRiser();
            }
        }

        private void UpdateHoldingChargeTick()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) { AbortJump("GRID INVALID"); return; }

            string hazard = core.Hazard(JumpPhase.wait, stateElapsedTicks);
            if (hazard != null)
            {
                AbortJump(hazard);
                return;
            }

            var cockpit = this.cockpit;

            if (mode == HyperspaceSystem.JumpMode.gpsWaypoint && SelectedGpsCoords.HasValue)
            {
                JumpDirection = Vector3D.Normalize(SelectedGpsCoords.Value - cockpit.WorldMatrix.Translation);
            }
            else
            {
                JumpDirection = cockpit.WorldMatrix.Forward;
                JumpDestination = mainGrid.PositionComp.GetPosition() + JumpDirection * jumpDistance;
            }

            if (HyperdriveSystem.AngleTo(cockpit, JumpDirection) <= alignmentToleranceDeg && canTransition)
                BeginCharge();
        }

        public IMyShipController GetShipController()
        {
            return core.controlSeat;
        }

        public IMyShipController cockpit { get { return core.cockpit; } }

        public bool HasHumanPilot()
        {
            return core.HasHumanPilot();
        }

        public bool HasSeatedPilot()
        {
            return core.HasSeatedPilot();
        }

        public void EnterFleetChargingLoop(long playerId)
        {
            if (!canTransition) return;

            if (state != CapState.idle) return;

            hostDrive?.MWhPerKm(true);
            if (!CanInitiateJump(playerId, false)) return;

            emergencyDropped = false;
            isFleetHolding = true;
            fleetStaggerTicks = 0;
            core.ResetWatch();
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;

            AimFleetJump();

            state = CapState.charging;
            stateElapsedTicks = 0;
            stateTotalTicks = (long)(48.0f * 60f);
            PlayLocalSound("fsd_cap_charge");
            SendNotification("FLEET FS DRIVE CHARGING - HOLDING FORMATION...", 4f, "White");
        }

        private void AimFleetJump()
        {
            var mainGrid = gridSystem.mainGrid;
            var seat = cockpit;
            JumpOrigin = mainGrid.PositionComp.GetPosition();
            if (mode == HyperspaceSystem.JumpMode.gpsWaypoint && SelectedGpsCoords.HasValue)
            {
                JumpDestination = SelectedGpsCoords.Value;
                JumpDirection = Vector3D.Normalize(JumpDestination - JumpOrigin);
                jumpDistance = Vector3D.Distance(JumpOrigin, JumpDestination);
            }
            else
            {
                JumpDirection = seat != null ? seat.WorldMatrix.Forward : mainGrid.WorldMatrix.Forward;
                jumpDistance = GetCurrentManualDistance();
                JumpDestination = JumpOrigin + (JumpDirection * jumpDistance);
            }
        }

        public void RetargetFleetHold()
        {
            if (!isFleetHolding || gridSystem?.mainGrid == null)
                return;

            AimFleetJump();
        }

        public void ExecuteFleetMemberJump(int staggerTicks, Vector3D relativeFormationOffset, Vector3D leaderJumpDirection, float syncJourneyDuration, long leaderGridId, MatrixD leaderDepartureOrientation, double leaderJumpDistance)
        {
            if (!canTransition) return;

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null || state != CapState.charging) return;

            isFleetHolding = false;
            fleetStaggerTicks = staggerTicks;
            fleetLeaderGridId = leaderGridId != 0L ? leaderGridId : mainGrid.EntityId;
            JumpOrientation = leaderDepartureOrientation != default(MatrixD) ? leaderDepartureOrientation : mainGrid.WorldMatrix.GetOrientation();
            JumpOrigin = mainGrid.PositionComp.GetPosition();

            double fleetDistance = leaderJumpDistance > 1.0 ? leaderJumpDistance : jumpDistance;
            Vector3D fleetDirection, fleetDestination;
            FleetJumpSystem.FleetPath(JumpOrigin, JumpOrientation, leaderJumpDirection, relativeFormationOffset, mode, SelectedGpsCoords, ref fleetDistance, out fleetDirection, out fleetDestination);
            JumpDirection = fleetDirection;
            JumpDestination = fleetDestination;
            jumpDistance = fleetDistance;

            Vector3D safeDest;
            double safeDist;
            if (HyperspaceSystem.TryAdjustDestinationForObstacles(gridSystem, fleetLeaderGridId, JumpOrigin, JumpDirection, jumpDistance, out safeDest, out safeDist, 0.0, 6000.0))
            {
                JumpDestination = safeDest;
                jumpDistance = safeDist;
            }

            double shipRadius = mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax();
            HyperspaceSystem.RegisterClaim(mainGrid.EntityId, JumpDestination, 500.0 + shipRadius, fleetLeaderGridId);

            transitDuration = syncJourneyDuration > 0f ? syncJourneyDuration : HyperspaceSystem.CalculateJourneyTime(jumpDistance);
            SendNotification("FLEET JUMP CONFIRMED - ENGAGING CAPITAL FS DRIVE...", 3f, "White");
        }

        private void StartEngageRiser()
        {
            if (!canTransition) return;

            state = CapState.engageRiser;
            stateElapsedTicks = 0;
            stateTotalTicks = (long)(1.0f * 60f);

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid != null)
            {
                JumpOrigin = mainGrid.PositionComp.GetPosition();
                JumpOrientation = AlignTo;
            }

            PlayLocalSound("fsd_cap_engage");
            SendNotification("ENGAGING CAPITAL FS DRIVE...", 2f, "Cyan");
        }

        private void UpdateEngageRiserTick()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            string hazard = core.Hazard(JumpPhase.runUp, stateElapsedTicks);
            if (hazard != null)
            {
                AbortJump(hazard);
                return;
            }

            if (isAuthorityMachine && stateTotalTicks > 0)
            {
                double turned = MathHelper.Clamp((double)stateElapsedTicks / stateTotalTicks, 0.0, 1.0);
                turned = turned * turned * (3.0 - 2.0 * turned);
                QuaternionD from = QuaternionD.CreateFromForwardUp(AlignFrom.Forward, AlignFrom.Up);
                QuaternionD to = QuaternionD.CreateFromForwardUp(AlignTo.Forward, AlignTo.Up);
                MatrixD pose = MatrixD.CreateFromQuaternion(QuaternionD.Slerp(from, to, turned));
                pose.Translation = mainGrid.PositionComp.GetPosition();
                HyperspaceSystem.TeleportWithRotation(mainGrid, pose);
            }

            if (stateElapsedTicks >= stateTotalTicks)
            {
                StartJumpIn();
            }
        }

        private void StartJumpIn()
        {
            if (!canTransition) return;

            if (isAuthorityMachine)
            {
                Vector3D safeDest;
                double safeDist;
                if (HyperspaceSystem.TryAdjustDestinationForObstacles(gridSystem, fleetLeaderGridId, JumpOrigin, JumpDirection, jumpDistance, out safeDest, out safeDist, 0.0, 6000.0))
                {
                    JumpDestination = safeDest;
                    jumpDistance = safeDist;
                }

                string refused = core.Enter(JumpOrigin, JumpDestination, jumpDistance);
                if (refused != null)
                {
                    AbortJump(refused);
                    return;
                }

                string powerFailure = core.EntryPowerFailure();
                if (powerFailure != null)
                {
                    EmergencyDrop(powerFailure);
                    return;
                }
            }

            state = CapState.jumpIn;
            hostDrive?.warpSystem?.GyroNerfer(true, 0f);
            hostDrive?.warpSystem?.WatchOccupants(true);
            stateElapsedTicks = 0;
            stateTotalTicks = (long)(jumpInSeconds * 60f);

            HyperspaceSystem.CollectPlayersOnGrid(gridSystem, PlayersInTransit);
            hostDrive?.SwitchOffForWipe(gridSystem);
            entryPreview = false;
            entryCrossed = false;
            exitBridge = false;

            var mainGrid = gridSystem.mainGrid;
            Vector3D forward = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : mainGrid.WorldMatrix.Forward;
            Vector3D center = mainGrid.PositionComp.WorldAABB.Center;

            double noseOffset, shipLength, crossRadius;
            ComputeShipExtents(forward, out noseOffset, out shipLength, out crossRadius);

            Vector3D wormholePos = center + (forward * noseOffset);

            double totalTravelDist = shipLength + 5.0;
            double stepDist = totalTravelDist / (12.0f * 60.0);

            currentWipe = new WipeSession
            {
                crossRadius = crossRadius,
                EntryWormholePos = wormholePos,
                PlaneOrigin = wormholePos,
                PlaneNormal = forward,
                stepDistance = stepDist
            };

            CollectAllBlocks(currentWipe);

            SpawnWormholeFlashFX("HyperspaceJumpOrigin", currentWipe.EntryWormholePos, forward, (float)crossRadius);

            BroadcastGlobalAudio(currentWipe.EntryWormholePos, "fsd_cap_jump_in", 30000f);

            core.ResetWatch();

            ClearPhysicsVelocities();
        }

        private bool TransitFailure(Vector3D position)
        {
            string failure = core.TransitFailure(stateElapsedTicks, position, false);
            if (failure == null)
                return false;

            EmergencyDrop(failure);
                return true;
        }

        private void UpdateJumpInTick()
        {
            if (currentWipe == null) return;

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            if (isAuthorityMachine && TransitFailure(mainGrid.PositionComp.GetPosition()))
                return;

            float elapsedSeconds = stateElapsedTicks / 60f;

            UpdateWormholeCloudFX(false);

            if (stateElapsedTicks == 60)
            {
                SpawnCloudWormholeFX(currentWipe.EntryWormholePos, currentWipe.PlaneNormal, (float)currentWipe.crossRadius);
            }

            if (elapsedSeconds >= jumpInWipeDelaySeconds)
            {
                MatrixD m = mainGrid.WorldMatrix;
                m.Translation += currentWipe.PlaneNormal * currentWipe.stepDistance;
                SafeTeleportMainGrid(m);

                if (!entryCrossed)
                    SliceBlocks(currentWipe, false);
            }

            UpdateEntryHyperspaceView(elapsedSeconds);

            if (stateElapsedTicks >= stateTotalTicks)
            {
                StartTransit();
            }
        }

        private void UpdateEntryHyperspaceView(float elapsedSeconds)
        {
            if (MyAPIGateway.Utilities.IsDedicated || currentWipe == null || elapsedSeconds < jumpInWipeDelaySeconds || !HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit))
                return;

            if (!entryPreview)
            {
                entryPreview = true;
                StartTransitTunnelFX(false);
            }

            var camera = MyAPIGateway.Session?.Camera;
            if (!entryCrossed && camera != null && Vector3D.Dot(camera.Position - currentWipe.PlaneOrigin, currentWipe.PlaneNormal) > 0.0)
            {
                entryCrossed = true;
                HyperspaceSunManager.instance.RequestSuppression(this, true);
                StartTransitSmoothReveal();
            }

            UpdateTransitTunnelFX(false);
            if (entryCrossed)
                UpdateTransitSmoothReveal();
        }

        private void StartTransit()
        {
            if (!canTransition) return;

            Vector3D safeDest;
            double safeDist;
            if (HyperspaceSystem.TryAdjustDestinationForObstacles(gridSystem, fleetLeaderGridId, JumpOrigin, JumpDirection, jumpDistance, out safeDest, out safeDist, 0.0, 6000.0))
            {
                JumpDestination = safeDest;
                jumpDistance = safeDist;
            }

            state = CapState.transit;
            stateElapsedTicks = 0;
            stateTotalTicks = (long)(transitDuration * 60f);
            destWarnTriggered = false;
            destPrejumpTriggered = false;
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;
            core.ResetWatch();

            HyperspaceSystem.CollectPlayersOnGrid(gridSystem, PlayersInTransit);

            if (!entryCrossed)
                StartTransitSmoothReveal();

            StopWormholeParticles();
            StartTransitTunnelFX();

            SendNotification("HYPERSPACE TRANSIT ACTIVE", 4f, "Cyan");
        }

        private static bool isAuthorityMachine { get { return NetAuthority.isAuthority; } }

        public bool BeginHyperdiction(int seed, Vector3D dropPos)
        {
            var mainGrid = gridSystem?.mainGrid;
            if (!canBeHyperdicted || mainGrid == null)
                return false;

            Vector3D localCenter = mainGrid.PositionComp.LocalAABB.Center;
            Vector3D catchCenter = Vector3D.Transform(localCenter, mainGrid.WorldMatrix);

            hyperdiction = new HyperdictionSequence(seed, HyperdictionSequence.MassOf(mainGrid),
                catchCenter, dropPos, JumpOrientation, JumpDirection, localCenter);
            catchRemainingTicks = Math.Max(0L, stateTotalTicks - stateElapsedTicks);

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                if (transitSound != null && transitSound.IsPlaying)
                    transitSound.StopSound(true);

                if (HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit))
                {
                    if (hyperdictionSound == null)
                        hyperdictionSound = new MyEntity3DSoundEmitter(null) { CanPlayLoopSounds = false };

                    hyperdictionSound.SetPosition(MyAPIGateway.Session?.Camera?.Position ?? catchCenter);
                    hyperdictionSound.SetVelocity(Vector3.Zero);
                    hyperdictionSound.PlaySound(WarpSound.Hyperdiction, true);
                }
            }

            SendNotification("CAPITAL FS DRIVE CONDUIT DESTABILIZING - HYPERDICTION DETECTED", 6f, "Red");
            return true;
        }

        public void AbortHyperdiction()
        {
            var seq = hyperdiction;
            var mainGrid = gridSystem?.mainGrid;
            if (seq == null || seq.isRecovering || mainGrid == null)
                return;

            Vector3D currentPos = mainGrid.PositionComp.GetPosition();
            Vector3D toDest = JumpDestination - currentPos;
            double dist = toDest.Length();

            if (dist > 1.0)
            {
                Vector3D newDir = toDest / dist;
                Vector3D oldDir = JumpDirection;

                Vector3D axis = Vector3D.Cross(oldDir, newDir);
                double axisLen = axis.Length();
                if (axisLen > 1e-6)
                {
                    MatrixD aimed = JumpOrientation * MatrixD.CreateFromAxisAngle(axis / axisLen, Math.Atan2(axisLen, Vector3D.Dot(oldDir, newDir)));
                    aimed.Translation = Vector3D.Zero;
                    JumpOrientation = aimed;
                }

                JumpOrigin = currentPos;
                JumpDirection = newDir;
                jumpDistance = dist;
            }

            stateElapsedTicks = 0;
            stateTotalTicks = Math.Max(catchRemainingTicks, 180L);
            transitDuration = stateTotalTicks / 60f;
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;

            seq.recoverStartTick = seq.elapsedTicks;

            if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                hyperdictionSound.StopSound(false);

            SendNotification("HYPERDICTION FIELD COLLAPSED - RESUMING TRANSIT", 4f, "White");
        }

        public void HyperdictionDrop()
        {
            var seq = hyperdiction;
            var mainGrid = gridSystem?.mainGrid;
            if (seq == null || mainGrid == null)
                return;

            HyperdictionRules.StartLockout(mainGrid);
            hostDrive?.warpSystem?.MaxOutHeat(hostDrive);

            Vector3D center, tangent;
            seq.PathAt(HyperdictionSequence.totalTicks, out center, out tangent);

            MatrixD cleanRot = seq.BaseRotationFor(tangent);
            JumpOrientation = cleanRot;
            JumpDirection = tangent;
            JumpDestination = seq.DropPos;
            jumpDistance = Vector3D.Distance(mainGrid.PositionComp.GetPosition(), seq.DropPos);

            MatrixD cleanPose = cleanRot;
            cleanPose.Translation = center - Vector3D.TransformNormal(seq.LocalCenter, cleanRot);
            SafeTeleportMainGrid(cleanPose);

            hyperdiction = null;
            hyperdictionAftermath = true;

            if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                hyperdictionSound.StopSound(false);

            StartJumpOut();
        }

        private void UpdateHyperdictionTick(MyCubeGrid mainGrid)
        {
            var seq = hyperdiction;
            seq.elapsedTicks++;
            int tick = seq.elapsedTicks;

            Vector3D center;
            MatrixD pose = seq.EvaluatePose(tick, out center);
            SafeTeleportMainGrid(pose);

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                {
                    hyperdictionSound.SetPosition(MyAPIGateway.Session?.Camera?.Position ?? center);
                    hyperdictionSound.SetVelocity(Vector3.Zero);
                }
            }

            UpdateTransitClientFX(seq.ShakeAt(tick), false);

            if (tick >= HyperdictionSequence.totalTicks)
            {
                if (isAuthorityMachine)
                    HyperdictionSession.instance?.OnSequenceComplete(this);
                else if (tick >= HyperdictionSequence.totalTicks + 120)
                    HyperdictionDrop();
            }
        }

        private void ApplyHyperdictionAftermath()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null)
                return;

            double blackoutSeconds = HyperdictionRules.aftermathSeconds;
            hostDrive?.StartBlackout(gridSystem, blackoutSeconds);
            core.StartBlackoutTimer(blackoutSeconds);

            if (mainGrid.Physics != null)
            {
                float spinPitch = MyUtils.GetRandomSign() * MyUtils.GetRandomFloat(2.5f, 5.0f) * 0.5f;
                float spinYaw = MyUtils.GetRandomSign() * MyUtils.GetRandomFloat(2.5f, 5.0f) * 0.5f;
                float spinRoll = MyUtils.GetRandomSign() * MyUtils.GetRandomFloat(3.5f, 6.0f) * 0.5f;
                mainGrid.Physics.AngularVelocity = new Vector3(spinPitch, spinYaw, spinRoll);

                Vector3D yeet = (mainGrid.WorldMatrix.Forward * 0.8)
                    + (mainGrid.WorldMatrix.Right * MyUtils.GetRandomFloat(-0.6f, 0.6f))
                    + (mainGrid.WorldMatrix.Up * MyUtils.GetRandomFloat(-0.6f, 0.6f));
                yeet.Normalize();
                mainGrid.Physics.LinearVelocity = (Vector3)(yeet * 50.0);
            }
        }

        private void UpdateTransitTick()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            if (hyperdiction != null && !hyperdiction.isRecovering)
            {
                UpdateHyperdictionTick(mainGrid);
                return;
            }

            float elapsedSeconds = stateElapsedTicks / 60f;
            float totalSeconds = transitDuration;

            float t;
            double speedMps;
            HyperspaceSystem.CalculateTransitProgress(elapsedSeconds, totalSeconds, jumpDistance, out t, out speedMps, decelSeconds: 0.0);

            currentTransitSpeed = speedMps / 1000.0;

            if (t >= 0.25f && !checkedObstacle25)
            {
                checkedObstacle25 = true;
                PerformTransitObstacleCheck();
            }
            if (t >= 0.50f && !checkedObstacle50)
            {
                checkedObstacle50 = true;
                PerformTransitObstacleCheck();
            }
            if (t >= 0.90f && !checkedObstacle90)
            {
                checkedObstacle90 = true;
                PerformTransitObstacleCheck();
            }

            Vector3D currentPos = JumpOrigin + (JumpDirection * (jumpDistance * t));

            if (isAuthorityMachine && TransitFailure(currentPos))
                return;

            MatrixD currentMatrix = JumpOrientation;
            currentMatrix.Translation = currentPos;

            float shakeMagnitude = 1.0f;
            if (hyperdiction != null)
            {
                hyperdiction.elapsedTicks++;
                currentMatrix = hyperdiction.ApplyOffsets(currentMatrix, hyperdiction.elapsedTicks);
                shakeMagnitude = Math.Max(shakeMagnitude, hyperdiction.ShakeAt(hyperdiction.elapsedTicks));
                if (hyperdiction.recoveryComplete)
                    hyperdiction = null;
            }

            SafeTeleportMainGrid(currentMatrix);

            ClearPhysicsVelocities();

            UpdateTransitClientFX(shakeMagnitude, true);

            float secondsRemaining = totalSeconds - elapsedSeconds;
            if (secondsRemaining <= 11.0f && !destWarnTriggered)
            {
                destWarnTriggered = true;
                BroadcastGlobalAudio(JumpDestination, "fsd_cap_incoming", 5000f);
            }

            if (secondsRemaining <= 9.0f && !destPrejumpTriggered)
            {
                destPrejumpTriggered = true;
                BroadcastGlobalAudio(JumpDestination, "fsd_cap_pre_jump", 5000f);
            }

            if (stateElapsedTicks >= stateTotalTicks)
            {
                StartJumpOut();
            }
        }

        private void UpdateTransitClientFX(float shakeMagnitude, bool playTransitLoop)
        {
            if (MyAPIGateway.Utilities.IsDedicated)
                return;

            bool isLocalOnboard = HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit);

            if (isLocalOnboard)
            {
                HyperspaceSunManager.instance.RequestSuppression(this, true);
                UpdateTransitTunnelFX(playTransitLoop);
                UpdateTransitSmoothReveal();

                var controller = MyAPIGateway.Session?.CameraController;
                bool isValidView = (controller is Sandbox.ModAPI.IMyCockpit) || (controller is VRage.Game.ModAPI.IMyCharacter) || (controller is Sandbox.ModAPI.Ingame.IMyCameraBlock);
                bool isSpectator = !isValidView;

                if (isSpectator && !spectatorHidden)
                {
                    isTransitRevealActive = false;
                    TransitRevealBlocks.Clear();
                    HideAllBlocks(currentWipe);
                    spectatorHidden = true;
                }
                else if (!isSpectator && spectatorHidden)
                {
                    RestoreAllBlocksVisibility(true);
                    spectatorHidden = false;
                }

                var activeCockpit = gridSystem?.LocalSeat() as Sandbox.Game.Entities.MyCockpit;
                if (activeCockpit != null)
                    activeCockpit.AddShake(hyperdiction == null ? ShakeShaper.Natural(shakeMagnitude, 0.7f) : shakeMagnitude);
            }
            else
            {
                HyperspaceSunManager.instance.ReleaseSuppression(this, true);
                isTransitRevealActive = false;
                TransitRevealBlocks.Clear();

                StopTransitParticles();
                if (transitSound != null && transitSound.IsPlaying)
                    transitSound.StopSound(true);
                if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                    hyperdictionSound.StopSound(true);
            }
        }

        private void PerformTransitObstacleCheck()
        {
            Vector3D safeDest;
            double safeDist;
            if (HyperspaceSystem.TryAdjustDestinationForObstacles(gridSystem, fleetLeaderGridId, JumpOrigin, JumpDirection, jumpDistance, out safeDest, out safeDist, 0.0, 6000.0))
            {
                JumpDestination = safeDest;
                jumpDistance = safeDist;
            }
        }

        public void StartJumpOut()
        {
            if (!canTransition) return;

            state = CapState.jumpOut;
            stateElapsedTicks = 0;
            stateTotalTicks = (long)(jumpOutSeconds * 60f);

            StopTransitSound();
            exitBridge = !MyAPIGateway.Utilities.IsDedicated && HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit);
            if (exitBridge)
            {
                if (tunnelParticle != null) tunnelParticle.StopEmitting(jumpOutWipeDelaySeconds);
            }
            else
            {
                StopTransitParticles();
                HyperspaceSunManager.instance.ReleaseSuppression(this, false);
            }

            var mainGrid = gridSystem.mainGrid;
            Vector3D forward = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : mainGrid.WorldMatrix.Forward;

            double noseOffset, shipLength, crossRadius;
            ComputeShipExtents(forward, out noseOffset, out shipLength, out crossRadius);

            BoundingBoxD destBox = new BoundingBoxD(JumpDestination - new Vector3D(100000), JumpDestination + new Vector3D(100000));
            var arrPlanet = MyGamePruningStructure.GetClosestPlanet(ref destBox);
            if (arrPlanet != null)
            {
                Vector3D pCenter = arrPlanet.PositionComp.GetPosition();
                Vector3D testDest = JumpDestination;
                Vector3D pSurf = arrPlanet.GetClosestSurfacePointGlobal(ref testDest);
                double minSafeAlt = 500.0 + crossRadius;
                double curAlt = (JumpDestination - pCenter).Length() - (pSurf - pCenter).Length();
                if (curAlt < minSafeAlt)
                {
                    Vector3D gNorm = Vector3D.Normalize(pSurf - pCenter);
                    JumpDestination = pSurf + (gNorm * minSafeAlt);
                }
            }

            isTransitRevealActive = false;
            TransitRevealBlocks.Clear();

            Vector3D exitWormholePos = JumpDestination;
            double totalTravelDist = shipLength + 5.0;
            double stepDist = totalTravelDist / (jumpOutWipeDurationSeconds * 60.0);

            Vector3D targetCenter = exitWormholePos - (forward * (noseOffset + 5.0));
            Vector3D currentOrigin = mainGrid.PositionComp.GetPosition();
            Vector3D currentCenter = mainGrid.PositionComp.WorldAABB.Center;
            Vector3D targetOrigin = targetCenter + (currentOrigin - currentCenter);

            MatrixD targetMatrix = JumpOrientation;
            targetMatrix.Translation = targetOrigin;
            SafeTeleportMainGrid(targetMatrix);
            core.LeaveJumpSignature();
            core.AddJumpHeat(jumpDistance, true);
            if (exitBridge && tunnelParticle != null)
                AimTunnel();

            currentWipe = new WipeSession
            {
                crossRadius = crossRadius,
                ExitWormholePos = exitWormholePos,
                PlaneOrigin = exitWormholePos,
                PlaneNormal = forward,
                stepDistance = stepDist
            };

            CollectAllBlocks(currentWipe);

            HideAllBlocks(currentWipe);

            SpawnWormholeFlashFX("HyperspaceJumpArrival", exitWormholePos, forward, (float)crossRadius);

            BroadcastGlobalAudio(exitWormholePos, "fsd_cap_jump_out", 30000f);

            ClearPhysicsVelocities();
        }

        private void UpdateJumpOutTick()
        {
            if (currentWipe == null) return;

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            float elapsedSeconds = stateElapsedTicks / 60f;

            UpdateWormholeCloudFX(true);

            if (exitBridge)
            {
                float bridge = elapsedSeconds / jumpOutWipeDelaySeconds;
                if (bridge >= 1f || !HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit))
                {
                    exitBridge = false;
                    StopTransitParticles();
                    HyperspaceSunManager.instance.ReleaseSuppression(this, false);
                }
                else
                {
                    UpdateTransitTunnelFX(false);
                }
            }

            if (stateElapsedTicks == 60)
            {
                SpawnCloudWormholeFX(currentWipe.ExitWormholePos, currentWipe.PlaneNormal, (float)currentWipe.crossRadius);
            }

            if (elapsedSeconds >= jumpOutWipeDelaySeconds && elapsedSeconds <= (jumpOutWipeDelaySeconds + jumpOutWipeDurationSeconds))
            {
                MatrixD m = mainGrid.WorldMatrix;
                m.Translation += currentWipe.PlaneNormal * currentWipe.stepDistance;
                SafeTeleportMainGrid(m);

                SliceBlocks(currentWipe, true);
            }

            if (stateElapsedTicks >= stateTotalTicks)
            {
                FinishJump();
            }
        }

        private void FinishJump()
        {
            if (!canTransition) return;

            hostDrive?.warpSystem?.WatchOccupants(false);
            hostDrive?.warpSystem?.GyroNerfer(false);
            exitBridge = false;
            RestoreAllBlocksVisibility();
            hostDrive?.RestoreAfterWipe();
            ClearPhysicsVelocities();
            CachedPhysicalGrids.Clear();
            StopParticles();
            StopAllSounds();

            PlayersInTransit.Clear();

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid != null)
            {
                HyperspaceSystem.UnregisterClaim(mainGrid.EntityId);
                FleetJumpSystem.UnregisterFleetGrid(mainGrid.EntityId);
            }
            fleetLeaderGridId = 0L;
            isFleetHolding = false;
            fleetStaggerTicks = 0;

            SelectedGpsCoords = null;
            selectedGpsName = string.Empty;

            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;
            core.ResetWatch();

            emergencyDropped = false;
            state = CapState.idle;
            stateElapsedTicks = 0;
            stateTotalTicks = 0;

            if (hyperdictionAftermath)
            {
                hyperdictionAftermath = false;
                ApplyHyperdictionAftermath();
                SendNotification("FS DRIVE FAILURE - HYPERDICTION AFTERMATH - POWER LOST", 5f, "Red");
                return;
            }

            SendNotification("CAPITAL FS DRIVE JUMP COMPLETE", 4f, "White");
        }

        public void AbortJump(string reason)
        {
            if (!canTransition) return;

            emergencyDropped = false;
            hostDrive?.warpSystem?.WatchOccupants(false);
            hostDrive?.warpSystem?.GyroNerfer(false);
            var mainGrid = gridSystem?.mainGrid;
            isFleetHolding = false;
            if (mainGrid != null && FleetJumpSystem.IsGridInFleet(mainGrid.EntityId))
                FleetJumpSystem.CancelFleetJump(mainGrid.EntityId, triggeringPlayerId);
            if (mainGrid != null)
            {
                HyperspaceSystem.UnregisterClaim(mainGrid.EntityId);
                FleetJumpSystem.UnregisterFleetGrid(mainGrid.EntityId);
            }
            fleetLeaderGridId = 0L;
            fleetStaggerTicks = 0;

            HyperspaceSunManager.instance.ReleaseSuppression(this, true);
            state = CapState.idle;
            core.Restabilize();

            hyperdiction = null;
            hyperdictionAftermath = false;
            if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                hyperdictionSound.StopSound(true);

            PlayersInTransit.Clear();
            StopAllSounds();
            StopParticles();
            RestoreAllBlocksVisibility();
            hostDrive?.RestoreAfterWipe();
            ClearPhysicsVelocities();
            CachedPhysicalGrids.Clear();

            if (mainGrid != null && (MyAPIGateway.Multiplayer.IsServer || MyAPIGateway.Utilities.IsDedicated))
            {
                Vector3D shipPos = mainGrid.PositionComp.GetPosition();
                BoundingBoxD dropBox = new BoundingBoxD(shipPos - new Vector3D(100000), shipPos + new Vector3D(100000));
                var dropPlanet = MyGamePruningStructure.GetClosestPlanet(ref dropBox);
                if (dropPlanet != null)
                {
                    Vector3D pCenter = dropPlanet.PositionComp.GetPosition();
                    Vector3D pSurf = dropPlanet.GetClosestSurfacePointGlobal(ref shipPos);
                    double shipRadius = mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax();
                    double minSafeAlt = 500.0 + shipRadius;
                    double curAlt = (shipPos - pCenter).Length() - (pSurf - pCenter).Length();
                    if (curAlt < minSafeAlt)
                    {
                        Vector3D gNorm = Vector3D.Normalize(pSurf - pCenter);
                        Vector3D safeDropPos = pSurf + (gNorm * minSafeAlt);
                        MatrixD safeMatrix = mainGrid.WorldMatrix;
                        safeMatrix.Translation = safeDropPos;
                        SafeTeleportMainGrid(safeMatrix);
                    }
                }
            }

            if (!string.IsNullOrEmpty(reason))
                core.Fizzle(triggeringPlayerId);
            SendNotification(reason, 5f, "Red");
        }

        public void EmergencyDrop(string reason = "EMERGENCY DROP - CONDUIT COLLAPSED", double blackoutSeconds = 5.0)
        {
            if (!canTransition) return;

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            core.AddJumpHeat(jumpDistance, false);

            Vector3D fxPos = mainGrid.PositionComp.WorldAABB.Center;
            Vector3D fxDir = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : (Vector3D)mainGrid.WorldMatrix.Forward;
            float fxRadius = (float)mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax();

            AbortJump(string.Empty);
            emergencyDropped = true;

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                SpawnWormholeFlashFX("HyperspaceJumpArrival", fxPos, fxDir, fxRadius);
                PlayLocalSound("SuperCruiseGravity");
            }

            core.DropPhysics(blackoutSeconds);

            SendNotification(reason, 5f, "Red");
        }

        private void ComputeShipExtents(Vector3D forward, out double noseOffset, out double shipLength, out double crossRadius)
        {
            noseOffset = 50.0;
            shipLength = 100.0;
            crossRadius = 30.0;

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            Vector3D center = mainGrid.PositionComp.WorldAABB.Center;

            List<IMyCubeGrid> attachedGrids = new List<IMyCubeGrid>();
            CollectShipGrids(attachedGrids);

            double maxFwd = double.MinValue;
            double minFwd = double.MaxValue;
            double maxPerpSq = 0.0;

            Vector3D[] corners = new Vector3D[8];

            foreach (var grid in attachedGrids)
            {
                if (grid == null || grid.MarkedForClose) continue;

                var mg = grid as MyCubeGrid;
                if (mg == null) continue;

                MyOrientedBoundingBoxD obb = new MyOrientedBoundingBoxD(mg.PositionComp.LocalAABB, mg.WorldMatrix);
                obb.GetCorners(corners, 0);

                for (int i = 0; i < 8; i++)
                {
                    Vector3D offset = corners[i] - center;
                    double fwdProj = Vector3D.Dot(offset, forward);
                    if (fwdProj > maxFwd) maxFwd = fwdProj;
                    if (fwdProj < minFwd) minFwd = fwdProj;

                    Vector3D perpOffset = offset - (forward * fwdProj);
                    double pSq = perpOffset.LengthSquared();
                    if (pSq > maxPerpSq) maxPerpSq = pSq;
                }
            }

            if (maxFwd > minFwd)
            {
                noseOffset = maxFwd;
                shipLength = maxFwd - minFwd;
                crossRadius = Math.Sqrt(maxPerpSq);
            }
            else
            {
                BoundingSphereD sphere = BoundingSphereD.CreateFromBoundingBox(mainGrid.PositionComp.WorldAABB);
                noseOffset = sphere.Radius;
                shipLength = sphere.Radius * 2.0;
                crossRadius = sphere.Radius;
            }
        }

        private void CollectAllBlocks(WipeSession session)
        {
            session.BlocksToHide.Clear();
            session.BlocksToReveal.Clear();
            session.HiddenBlocks.Clear();
            session.HiddenFatBlocks.Clear();
            session.accumulatedTravel = 0.0;

            RefreshCachedPhysicalGrids();

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            List<IMyCubeGrid> attachedGrids = new List<IMyCubeGrid>();
            CollectShipGrids(attachedGrids);

            foreach (var grid in attachedGrids)
            {
                if (grid == null || grid.MarkedForClose) continue;
                List<IMySlimBlock> blockList = new List<IMySlimBlock>();
                grid.GetBlocks(blockList);
                for (int i = 0; i < blockList.Count; i++)
                {
                    var block = blockList[i];
                    if (block == null) continue;
                    Vector3D blockCenter;
                    block.ComputeWorldCenter(out blockCenter);
                    double initialDot = Vector3D.Dot(blockCenter - session.PlaneOrigin, session.PlaneNormal);
                    
                    var data = new BlockWipeData { block = block, triggerTravel = -initialDot };
                    session.BlocksToHide.Add(data);
                    session.BlocksToReveal.Add(data);
                }
            }

            session.BlocksToHide.Sort((a, b) => b.triggerTravel.CompareTo(a.triggerTravel));
            session.BlocksToReveal.Sort((a, b) => b.triggerTravel.CompareTo(a.triggerTravel));
        }

        private void SliceBlocks(WipeSession session, bool reveal)
        {
            session.accumulatedTravel += session.stepDistance;

            var blocks = reveal ? session.BlocksToReveal : session.BlocksToHide;
            for (int i = blocks.Count - 1; i >= 0; i--)
            {
                var data = blocks[i];
                if (data.block == null)
                {
                    blocks.RemoveAt(i);
                    continue;
                }

                if (session.accumulatedTravel <= data.triggerTravel)
                    break;

                if (reveal)
                    RevealBlock(data.block, session);
                else
                    HideBlock(data.block, session);
                blocks.RemoveAt(i);
            }
        }

        private void HideAllBlocks(WipeSession session)
        {
            if (session == null || session.BlocksToReveal == null) return;
            for (int i = 0; i < session.BlocksToReveal.Count; i++)
            {
                var data = session.BlocksToReveal[i];
                if (data.block != null)
                {
                    HideBlock(data.block, session);
                }
            }
        }

        private void StartTransitSmoothReveal()
        {
            isTransitRevealActive = false;
            TransitRevealBlocks.Clear();
            transitRevealIndex = 0;

            if (MyAPIGateway.Utilities.IsDedicated) return;

            var localPlayer = MyAPIGateway.Session?.Player;
            bool isOnBoard = false;
            if (localPlayer != null)
            {
                for (int i = 0; i < PlayersInTransit.Count; i++)
                {
                    var p = PlayersInTransit[i];
                    if (p != null && p.IdentityId == localPlayer.IdentityId)
                    {
                        isOnBoard = true;
                        break;
                    }
                }
            }
            if (!isOnBoard) return;

            if (currentWipe != null && currentWipe.BlocksToReveal != null && currentWipe.BlocksToReveal.Count > 0)
            {
                int count = currentWipe.BlocksToReveal.Count;
                for (int i = count - 1; i >= 0; i--)
                {
                    var b = currentWipe.BlocksToReveal[i].block;
                    if (b != null)
                    {
                        TransitRevealBlocks.Add(b);
                    }
                }
            }
            else
            {
                var mainGrid = gridSystem?.mainGrid;
                if (mainGrid != null)
                {
                    List<IMyCubeGrid> attachedGrids = new List<IMyCubeGrid>();
                    CollectShipGrids(attachedGrids);

                    foreach (var grid in attachedGrids)
                    {
                        if (grid == null || grid.MarkedForClose) continue;
                        List<IMySlimBlock> blockList = new List<IMySlimBlock>();
                        grid.GetBlocks(blockList);
                        TransitRevealBlocks.AddRange(blockList);
                    }
                }
            }

            if (TransitRevealBlocks.Count == 0) return;

            transitRevealPerTick = Math.Max(1, (TransitRevealBlocks.Count + transitRevealTicks - 1) / transitRevealTicks);
            isTransitRevealActive = true;
        }

        private void UpdateTransitSmoothReveal()
        {
            if (!isTransitRevealActive) return;

            int total = TransitRevealBlocks.Count;
            int end = Math.Min(transitRevealIndex + transitRevealPerTick, total);

            for (int i = transitRevealIndex; i < end; i++)
            {
                var b = TransitRevealBlocks[i];
                if (b != null)
                {
                    RevealBlock(b, currentWipe);
                }
            }

            transitRevealIndex = end;

            if (transitRevealIndex >= total)
            {
                isTransitRevealActive = false;
                TransitRevealBlocks.Clear();

                var mainGrid = gridSystem?.mainGrid;
                if (mainGrid != null)
                {
                    List<IMyCubeGrid> attachedGrids = new List<IMyCubeGrid>();
                    CollectShipGrids(attachedGrids);

                    foreach (var grid in attachedGrids)
                    {
                        var mg = grid as MyCubeGrid;
                        if (mg != null && mg.Render != null)
                        {
                            mg.Render.Visible = true;
                        }
                    }
                }
            }
        }

        public void RestoreAllBlocksVisibility(bool forceForAll = true)
        {
            isTransitRevealActive = false;
            TransitRevealBlocks.Clear();

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            if (!forceForAll)
            {
                var localPlayer = MyAPIGateway.Session?.Player;
                bool isOnBoard = false;
                if (localPlayer != null)
                {
                    for (int i = 0; i < PlayersInTransit.Count; i++)
                    {
                        var p = PlayersInTransit[i];
                        if (p != null && p.IdentityId == localPlayer.IdentityId)
                        {
                            isOnBoard = true;
                            break;
                        }
                    }
                }
                if (!isOnBoard) return;
            }

            List<IMyCubeGrid> attachedGrids = new List<IMyCubeGrid>();
            CollectShipGrids(attachedGrids);

            foreach (var grid in attachedGrids)
            {
                if (grid == null || grid.MarkedForClose) continue;
                List<IMySlimBlock> blockList = new List<IMySlimBlock>();
                grid.GetBlocks(blockList);
                for (int i = 0; i < blockList.Count; i++)
                {
                    var b = blockList[i];
                    if (b != null)
                    {
                        RevealBlock(b, currentWipe);
                    }
                }

                var mg = grid as MyCubeGrid;
                if (mg != null && mg.Render != null)
                {
                    mg.Render.Visible = true;
                }
            }

            if (currentWipe != null)
            {
                currentWipe.HiddenBlocks.Clear();
                currentWipe.HiddenFatBlocks.Clear();
            }
        }

        private static void SetSubpartsTransparency(MyEntitySubpart subpart, float transparency)
        {
            if (subpart == null) return;
            if (subpart.Render != null)
            {
                subpart.Render.Visible = true;
                subpart.Render.Transparency = transparency;
                subpart.Render.UpdateTransparency();
            }
            if (subpart.Subparts != null)
            {
                foreach (var child in subpart.Subparts.Values)
                {
                    SetSubpartsTransparency(child, transparency);
                }
            }
        }

        private void HideBlock(IMySlimBlock block, WipeSession session)
        {
            if (block == null) return;
            if (MyAPIGateway.Utilities.IsDedicated) return;

            try
            {
                block.Dithering = -1f;

                var fat = block.FatBlock;
                if (fat != null)
                {
                    bool isLocalFirstPersonCockpit = false;
                    var cockpit = fat as IMyCockpit;
                    if (cockpit != null && cockpit.Pilot != null)
                    {
                        var localChar = MyAPIGateway.Session?.Player?.Character;
                        if (localChar != null && cockpit.Pilot.EntityId == localChar.EntityId && cockpit.IsInFirstPersonView)
                        {
                            isLocalFirstPersonCockpit = true;
                        }
                    }

                    if (!isLocalFirstPersonCockpit)
                    {
                        var fatEntity = fat as MyCubeBlock;
                        if (fatEntity != null)
                        {
                            if (fatEntity.Render != null)
                            {
                                fatEntity.Render.Transparency = -1f;
                                fatEntity.Render.UpdateTransparency();
                            }

                            if (fatEntity.Subparts != null)
                            {
                                foreach (var sub in fatEntity.Subparts.Values)
                                {
                                    SetSubpartsTransparency(sub, -1f);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception) { }
        }

        private void RevealBlock(IMySlimBlock block, WipeSession session)
        {
            if (block == null) return;
            if (MyAPIGateway.Utilities.IsDedicated) return;

            try
            {
                block.Dithering = 0f;

                var fat = block.FatBlock;
                if (fat != null)
                {
                    var fatEntity = fat as MyCubeBlock;
                    if (fatEntity != null)
                    {
                        if (fatEntity.Render != null)
                        {
                            fatEntity.Render.Visible = true;
                            fatEntity.Render.Transparency = 0f;
                            fatEntity.Render.UpdateTransparency();
                        }

                        if (fatEntity.Subparts != null)
                        {
                            foreach (var sub in fatEntity.Subparts.Values)
                            {
                                SetSubpartsTransparency(sub, 0f);
                            }
                        }
                    }
                }
            }
            catch (Exception) { }
        }

        private void SafeTeleportMainGrid(MatrixD targetMatrix)
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            if (MyAPIGateway.Multiplayer.IsServer || MyAPIGateway.Utilities.IsDedicated)
            {
                if (hyperdiction != null)
                    HyperspaceSystem.TeleportWithRotation(mainGrid, targetMatrix);
                else
                    mainGrid.Teleport(targetMatrix);
            }

            ClearPhysicsVelocities();
        }

        private void RefreshCachedPhysicalGrids()
        {
            CachedPhysicalGrids.Clear();
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null || mainGrid.MarkedForClose) return;

            CollectShipGrids(CachedPhysicalGrids);
        }

        private void CollectShipGrids(List<IMyCubeGrid> grids)
        {
            grids.Clear();
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null)
                return;

            foreach (var g in gridSystem.gridGroup)
            {
                if (g != null && !g.MarkedForClose)
                    grids.Add(g);
            }
            if (!grids.Contains(mainGrid))
                grids.Add(mainGrid);
        }

        private void ClearPhysicsVelocities()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            if (CachedPhysicalGrids.Count == 0)
            {
                RefreshCachedPhysicalGrids();
            }

            for (int i = 0; i < CachedPhysicalGrids.Count; i++)
            {
                var g = CachedPhysicalGrids[i];
                if (g == null || g.MarkedForClose) continue;

                var mg = g as MyCubeGrid;
                if (mg != null && mg.Physics != null)
                {
                    mg.Physics.LinearVelocity = Vector3.Zero;
                    mg.Physics.AngularVelocity = Vector3.Zero;
                }
            }
        }

        public bool IsProximityDanger(MatrixD gridMatrix, MyCubeGrid warpGrid)
        {
            return core.IsProximityDanger(gridMatrix, warpGrid);
        }

        private void StopLocalSound()
        {
            if (localEmitter != null && localEmitter.IsPlaying)
            {
                localEmitter.StopSound(false);
            }
        }

        private void PlayLocalSound(string subtypeId)
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;
            try
            {
                if (localEmitter == null)
                {
                    var cubeGrid = hostDrive?.block?.CubeGrid as MyCubeGrid;
                    if (cubeGrid != null)
                    {
                        localEmitter = new MyEntity3DSoundEmitter(cubeGrid)
                        {
                            CanPlayLoopSounds = true
                        };
                    }
                }

                if (localEmitter != null)
                {
                    var soundPair = new MySoundPair(subtypeId);
                    localEmitter.PlaySound(soundPair);
                }
            }
            catch (Exception) { }
        }

        private void StopAllSounds()
        {
            try
            {
                if (localEmitter != null && localEmitter.IsPlaying)
                    localEmitter.StopSound(true);

                if (transitSound != null && transitSound.IsPlaying)
                    transitSound.StopSound(true);
            }
            catch (Exception) { }
        }

        private void StopTransitSound()
        {
            try
            {
                if (transitSound != null && transitSound.IsPlaying)
                    transitSound.StopSound(false);
            }
            catch (Exception) { }
        }

        private void SpawnWormholeFlashFX(string effect, Vector3D pos, Vector3D dir, float radius)
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;

            try
            {
                StopWormholeParticles();

                MatrixD matrix = MatrixD.CreateWorld(pos, -dir, JumpOrientation.Up);
                float scale = MathHelper.Clamp(radius / 12f, 4.0f, 18f);

                MyParticlesManager.TryCreateParticleEffect(effect, ref matrix, ref pos, uint.MaxValue, out wormholeFlashParticle);
                if (wormholeFlashParticle != null)
                {
                    wormholeFlashParticle.UserScale = scale;
                }
            }
            catch (Exception) { }
        }

        private void UpdateWormholeCloudFX(bool exit)
        {
            if (currentWipe == null || MyAPIGateway.Utilities.IsDedicated) return;

            try
            {
                Vector3D pos = exit ? currentWipe.ExitWormholePos : currentWipe.EntryWormholePos;
                float phaseSeconds = exit ? jumpOutSeconds : jumpInSeconds;
                MatrixD m = MatrixD.CreateWorld(pos, -currentWipe.PlaneNormal, JumpOrientation.Up);

                if (wormholeCloudParticle != null && !wormholeCloudParticle.IsStopped)
                {
                    wormholeCloudParticle.WorldMatrix = m;

                    float cloudAge = (stateElapsedTicks - 60f) / 60f;
                    if (cloudAge >= 0)
                    {
                        float baseScale = MathHelper.Clamp((float)currentWipe.crossRadius / 12f, 4.0f, 18f);
                        float scaleMultiplier = 1f;

                        if (cloudAge < 2.0f)
                            scaleMultiplier = cloudAge / 2.0f;
                        else if (cloudAge > (phaseSeconds - 1f - 2.0f))
                            scaleMultiplier = 1f - MathHelper.Clamp((cloudAge - (phaseSeconds - 1f - 2.0f)) / 2.0f, 0f, 1f);

                        wormholeCloudParticle.UserScale = baseScale * scaleMultiplier;
                    }
                }
            }
            catch (Exception) { }
        }

        private void SpawnCloudWormholeFX(Vector3D pos, Vector3D dir, float radius)
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;

            try
            {
                if (wormholeCloudParticle != null)
                {
                    wormholeCloudParticle.Stop();
                }

                MatrixD matrix = MatrixD.CreateWorld(pos, -dir, JumpOrientation.Up);
                float scale = MathHelper.Clamp(radius / 12f, 4.0f, 18f);

                if (!MyParticlesManager.TryCreateParticleEffect("CapitalWarpCloud", ref matrix, ref pos, uint.MaxValue, out wormholeCloudParticle))
                {
                    MyParticlesManager.TryCreateParticleEffect("WarpTunnel", ref matrix, ref pos, uint.MaxValue, out wormholeCloudParticle);
                }

                if (wormholeCloudParticle != null)
                {
                    wormholeCloudParticle.UserScale = scale;
                }
            }
            catch (Exception) { }
        }

        private void StartTransitTunnelFX(bool playLoop = true)
        {
            if (MyAPIGateway.Utilities.IsDedicated || gridSystem?.mainGrid == null) return;
            if (!HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit)) return;

            try
            {
                AimTunnel();

                if (!playLoop)
                    return;

                if (transitSound == null)
                {
                    transitSound = new MyEntity3DSoundEmitter(null)
                    {
                        CanPlayLoopSounds = true
                    };
                }

                Vector3D soundAnchor = (MyAPIGateway.Session?.Camera != null)
                    ? MyAPIGateway.Session.Camera.Position
                    : gridSystem.mainGrid.PositionComp.WorldAABB.Center;

                transitSound.SetPosition(soundAnchor);
                transitSound.SetVelocity(Vector3.Zero);
                transitSound.PlaySound(new MySoundPair("inHyperSpace"), true);
                transitSound.VolumeMultiplier = 1f;
            }
            catch (Exception) { }
        }

        private void AimTunnel()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null)
                return;

            MatrixD matrix = HyperspaceSystem.TunnelMatrix(mainGrid, JumpDirection, mainGrid.WorldMatrix.Up);
            if (tunnelParticle == null)
                tunnelParticle = HyperspaceSystem.SpawnTunnelParticle(mainGrid, matrix);
            else
                tunnelParticle.WorldMatrix = matrix;
        }

        private void UpdateTransitTunnelFX(bool playTransitLoop = true)
        {
            if (MyAPIGateway.Utilities.IsDedicated || gridSystem?.mainGrid == null) return;

            if (!HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit))
            {
                if (transitSound != null && transitSound.IsPlaying)
                {
                    transitSound.StopSound(true);
                }
                StopTransitParticles();
                return;
            }

            try
            {
                AimTunnel();

                if (transitSound != null)
                {
                    Vector3D soundAnchor = (MyAPIGateway.Session?.Camera != null)
                        ? MyAPIGateway.Session.Camera.Position
                        : gridSystem.mainGrid.PositionComp.WorldAABB.Center;

                    transitSound.SetPosition(soundAnchor);
                    transitSound.SetVelocity(Vector3.Zero);

                    if (playTransitLoop && !transitSound.IsPlaying)
                    {
                        transitSound.PlaySound(new MySoundPair("inHyperSpace"), true);
                    }
                }
            }
            catch (Exception) { }
        }

        private void StopWormholeParticles()
        {
            try
            {
                if (wormholeFlashParticle != null)
                {
                    wormholeFlashParticle.Stop();
                    wormholeFlashParticle = null;
                }
                if (wormholeCloudParticle != null)
                {
                    wormholeCloudParticle.Stop();
                    wormholeCloudParticle = null;
                }
            }
            catch (Exception) { }
        }

        private void StopTransitParticles()
        {
            if (tunnelParticle != null)
            {
                tunnelParticle.Stop(false);
                tunnelParticle = null;
            }
        }

        private void StopParticles()
        {
            StopWormholeParticles();
            StopTransitParticles();
        }

        public static void BroadcastGlobalAudio(Vector3D pos, string soundSubtype, float maxDist)
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;

            try
            {
                if (MyAPIGateway.Session?.Camera != null)
                {
                    double dist = Vector3D.Distance(pos, MyAPIGateway.Session.Camera.Position);
                    if (dist <= maxDist * 1.5)
                    {
                        var soundPair = new MySoundPair(soundSubtype);
                        MyEntity3DSoundEmitter emitter = new MyEntity3DSoundEmitter(null);
                        emitter.SetPosition(pos);
                        emitter.PlaySound(soundPair);
                    }
                }
            }
            catch (Exception) { }
        }
    }
}
