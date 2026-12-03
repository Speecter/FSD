using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces.Terminal;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.Game.Models;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using ProtoBuf;
using VRageRender;

namespace WarpDriveMod
{
    public class HyperspaceSystem : IHyperdictionVictim, IFleetJumpDrive
    {
        public enum HyperState
        {
            idle,
            charging,
            holdingCharge,
            countdown,
            active
        }

        public enum JumpMode
        {
            manualDistance,
            gpsWaypoint
        }

        public const float countdownSeconds = 5.0f;
        public const float transitBaseSeconds = 2.0f;
        public const float transitAccelSeconds = 0.5f;
        public const float alignmentToleranceDeg = 5.0f;
        public const float alignmentBreakDeg = 6.5f;

        public const double minJumpDistance = 500000.0;
        public const double hardMaxJumpDistance = 25000000.0;

        public HyperState state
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

        private HyperState currentState = HyperState.idle;
        private bool stateDirty;
        private bool applyingServerState;
        private bool emergencyDropped;
        private bool canTransition { get { return isAuthorityMachine || applyingServerState; } }

        public JumpMode mode { get; set; } = JumpMode.manualDistance;

        public float jumpDistanceRatio
        {
            get { return hostDrive != null ? hostDrive.rangeRatio : 1f; }
            set { if (hostDrive != null) hostDrive.rangeRatio = value; }
        }

        public string selectedGpsName { get; set; } = string.Empty;
        public Vector3D? SelectedGpsCoords { get; set; } = null;

        public Vector3D JumpOrigin { get; private set; }
        public Vector3D JumpDestination { get; private set; }
        public Vector3D JumpDirection { get; private set; }
        public MatrixD JumpOrientation { get; private set; } = MatrixD.Identity;
        public double jumpDistance { get; private set; }
        public float journeyDuration { get; private set; }

        public GridSystem gridSystem { get; private set; }
        public WarpDrive hostDrive { get; private set; }

        private long chargeElapsedTicks = 0;
        private long chargeTotalTicks = (long)(10.0f * 60f);
        private long holdElapsedTicks = 0;
        private long countdownElapsedTicks = 0;
        private long countdownTotalTicks = (long)(countdownSeconds * 60f);

        private MyEntity3DSoundEmitter sound;
        private MySoundPair CurrentSound = null;
        private MyParticleEffect chargeParticle;
        private float baseChargeScale = 1.0f;
        private HyperTunnel tunnelParticle;
        private MyParticleEffect arrivalTrailParticle;
        private long transitElapsedTicks = 0;
        private long transitTotalTicks = 0;
        public double currentTransitSpeed { get; private set; }

        public long triggeringPlayerId { get; private set; }
        public float chargeSecondsLeft { get { return Math.Max(0f, (chargeTotalTicks - chargeElapsedTicks) / 60f); } }
        public float chargeProgress { get { return chargeTotalTicks > 0 ? MathHelper.Clamp((float)chargeElapsedTicks / chargeTotalTicks, 0f, 1f) : 0f; } }
        public float countdownSecondsLeft { get { return Math.Max(0f, (countdownTotalTicks - countdownElapsedTicks) / 60f); } }
        public float countdownProgress { get { return countdownTotalTicks > 0 ? MathHelper.Clamp((float)countdownElapsedTicks / countdownTotalTicks, 0f, 1f) : 0f; } }
        public float transitSecondsLeft { get { return Math.Max(0f, (transitTotalTicks - transitElapsedTicks) / 60f); } }

        public float transitShakeMagnitude
        {
            get
            {
                float shake = CalculateCurrentShake(transitElapsedTicks, transitTotalTicks);
                if (hyperdiction != null)
                    shake = Math.Max(shake, hyperdiction.ShakeAt(hyperdiction.elapsedTicks));
                return shake;
            }
        }

        public float transitDistanceProgress
        {
            get
            {
                if (transitTotalTicks <= 0)
                    return 0f;

                float progress;
                double speed;
                CalculateTransitProgress(transitElapsedTicks / 60.0, transitTotalTicks / 60.0, jumpDistance, out progress, out speed);
                return progress;
            }
        }

        public bool isFleetJump
        {
            get
            {
                var mainGrid = gridSystem?.mainGrid;
                return (mainGrid != null && FleetJumpSystem.IsGridInFleet(mainGrid.EntityId)) || isFleetHolding || fleetStaggerTicks > 0 || fleetLeaderGridId != 0L;
            }
        }

        public bool TryGetAlignTarget(IMyShipController cockpit, out Vector3D dir)
        {
            dir = Vector3D.Zero;
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null || cockpit == null)
                return false;

            bool isFleet = isFleetJump;
            if (isFleet && JumpOrientation != default(MatrixD))
                dir = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : (Vector3D)JumpOrientation.Forward;
            else if (JumpDirection.LengthSquared() > 0.001)
                dir = JumpDirection;
            else if (JumpDestination != Vector3D.Zero)
                dir = JumpDestination - cockpit.WorldMatrix.Translation;
            else
                return false;

            if (dir.LengthSquared() < 1e-9)
                return false;

            dir.Normalize();
            return true;
        }

        private bool checkedObstacle25 = false;
        private bool checkedObstacle50 = false;
        private bool checkedObstacle90 = false;
        private bool triggeredArrivalLeadFX = false;

        public bool isFleetHolding { get; private set; } = false;
        private int fleetStaggerTicks = 0;
        public float fleetSynchronizedJourneyDuration { get; private set; } = 0f;
        public long fleetLeaderGridId { get; set; } = 0L;

        private struct ArrivalClaim
        {
            public long gridId;
            public long fleetLeaderId;
            public Vector3D Destination;
            public double safetyRadius;
        }

        private static readonly List<ArrivalClaim> ArrivalClaims = new List<ArrivalClaim>();

        public static void RegisterClaim(long gridId, Vector3D dest, double radius, long fleetLeaderId = 0L)
        {
            UnregisterClaim(gridId);
            ArrivalClaims.Add(new ArrivalClaim { gridId = gridId, fleetLeaderId = fleetLeaderId, Destination = dest, safetyRadius = radius });
        }

        public static void UnregisterClaim(long gridId)
        {
            ArrivalClaims.RemoveAll(c => c.gridId == gridId);
        }

        private const float hyperspaceShakeBase = 1.0f;
        private const float hyperspaceShakePeak = 1.5f;

        private float CalculateCurrentShake(long elapsedTicks, long totalTicks)
        {
            if (totalTicks <= 0)
                return hyperspaceShakeBase;

            float remainingTicks = Math.Max(0, totalTicks - elapsedTicks);

            const float entryTicks = 180f;
            if (elapsedTicks < entryTicks)
            {
                float factor = 1.0f - (elapsedTicks / entryTicks);
                factor = factor * factor * (3f - 2f * factor);
                return MathHelper.Lerp(hyperspaceShakeBase, hyperspaceShakePeak, factor);
            }

            const float exitWindowTicks = 300f;
            if (remainingTicks <= exitWindowTicks)
            {
                float factor = 1.0f - (remainingTicks / exitWindowTicks);
                factor = factor * factor * (3f - 2f * factor);
                return MathHelper.Lerp(hyperspaceShakeBase, hyperspaceShakePeak, factor);
            }

            return hyperspaceShakeBase;
        }

        private MyEntity3DSoundEmitter transitSound;
        private MyEntity3DSoundEmitter jumpOriginSound;
        private MyEntity3DSoundEmitter jumpArrivalSound;

        internal readonly HyperdriveSystem core;

        public HyperdictionSequence hyperdiction { get; private set; }
        private MyEntity3DSoundEmitter hyperdictionSound;
        private bool hyperdictionLeadFxSpawned = false;

        public MyCubeGrid hyperdictionGrid { get { return gridSystem?.mainGrid; } }
        public bool canBeHyperdicted { get { return state == HyperState.active && hyperdiction == null && gridSystem?.mainGrid != null && !gridSystem.mainGrid.MarkedForClose; } }

        private readonly List<IMyPlayer> PlayersInTransit = new List<IMyPlayer>();

        public HyperspaceSystem(WarpDrive drive, GridSystem gridSystem)
        {
            hostDrive = drive;
            this.gridSystem = gridSystem;
            core = new HyperdriveSystem(this);

            WarpDriveSession.instance?.HyperspaceSystems.Add(this);

            if (!MyAPIGateway.Utilities.IsDedicated && gridSystem?.mainGrid != null)
            {
                sound = new MyEntity3DSoundEmitter(gridSystem.mainGrid)
                {
                    CanPlayLoopSounds = true
                };

                transitSound = new MyEntity3DSoundEmitter(null)
                {
                    CanPlayLoopSounds = true
                };

                jumpOriginSound = new MyEntity3DSoundEmitter(null)
                {
                    CanPlayLoopSounds = true
                };

                jumpArrivalSound = new MyEntity3DSoundEmitter(null)
                {
                    CanPlayLoopSounds = true
                };
            }
        }

        public void Close()
        {
            hostDrive?.warpSystem?.WatchOccupants(false);
            hostDrive?.warpSystem?.GyroNerfer(false);
            HyperspaceSunManager.instance.ReleaseSuppression(this, true);
            WarpDriveSession.instance?.HyperspaceSystems.Remove(this);
            if (state != HyperState.idle)
            {
                AbortJump("FS DRIVE CLOSED");
            }
            StopSound();
            StopChargeParticles();
            StopTunnelParticle();
            StopArrivalTrailParticle();
        }

        public double clearanceMinReach { get { return 5000.0; } }

        public void SendMessage(string msg, float seconds = 5, string font = "White", long playerId = 0L)
        {
            if (string.IsNullOrEmpty(msg))
                return;

            HudEvents.PostDrive(gridSystem?.mainGrid?.EntityId ?? 0L, playerId, msg, HudEvents.Classify(msg, font), seconds);
        }

        private struct SoundEventTracker
        {
            public Vector3D Position;
            public long timestampTicks;
        }

        private static readonly List<SoundEventTracker> RecentOriginEvents = new List<SoundEventTracker>();
        private static readonly List<SoundEventTracker> RecentArrivalEvents = new List<SoundEventTracker>();

        public static void Unload()
        {
            ArrivalClaims.Clear();
            RecentOriginEvents.Clear();
            RecentArrivalEvents.Clear();
            PlanetCache.Clear();
            planetCacheTick = long.MinValue;
            HyperdriveSystem.signatureFleets.Clear();
            HyperdriveSystem.signatureMarkers.Clear();
            HyperdriveSystem.signaturePlayers.Clear();
            HyperdriveSystem.signatureEmitter = null;
        }

        private static float CalculateSpatialFleetVolumeScale(Vector3D pos, List<SoundEventTracker> eventList)
        {
            long now = DateTime.UtcNow.Ticks;
            long windowTicks = TimeSpan.FromSeconds(1.5).Ticks;

            for (int i = eventList.Count - 1; i >= 0; i--)
            {
                if (now - eventList[i].timestampTicks > windowTicks)
                    eventList.RemoveAt(i);
            }

            eventList.Add(new SoundEventTracker { Position = pos, timestampTicks = now });

            int count = 0;
            for (int i = 0; i < eventList.Count; i++)
            {
                if (Vector3D.DistanceSquared(pos, eventList[i].Position) <= 9000000.0)
                    count++;
            }

            if (count <= 1) return 1.0f;
            return (float)(1.0 / Math.Sqrt(count));
        }

        private void PlaySound(MySoundPair soundPair, float volume = 1f)
        {
            if (MyAPIGateway.Utilities.IsDedicated || gridSystem?.mainGrid == null || soundPair == null) return;
            if (sound == null)
            {
                sound = new MyEntity3DSoundEmitter(gridSystem.mainGrid)
                {
                    CanPlayLoopSounds = true
                };
            }
            sound.CanPlayLoopSounds = true;
            sound.SetPosition(gridSystem.mainGrid.PositionComp.GetPosition());

            if (CurrentSound == soundPair && sound.IsPlaying)
                return;

            CurrentSound = soundPair;

            float volumeScale = 1.0f;
            long gridId = gridSystem.mainGrid.EntityId;
            if (FleetJumpSystem.IsGridInFleet(gridId))
            {
                var lobby = FleetJumpSystem.GetLobbyForGrid(gridId);
                int count = lobby?.Members?.Count ?? 1;
                if (count > 1)
                {
                    volumeScale = (float)(1.0 / Math.Sqrt(count));
                }
            }

            sound.VolumeMultiplier = volumeScale * volume;
            sound.PlaySound(soundPair, true);
        }

        private void PlayJumpSound(MySoundPair soundPair, bool arrival)
        {
            if (MyAPIGateway.Utilities.IsDedicated || soundPair == null) return;
            try
            {
                if (jumpOriginSound == null)
                    jumpOriginSound = new MyEntity3DSoundEmitter(null) { CanPlayLoopSounds = true };
                if (jumpArrivalSound == null)
                    jumpArrivalSound = new MyEntity3DSoundEmitter(null) { CanPlayLoopSounds = true };

                var emitter = arrival ? jumpArrivalSound : jumpOriginSound;
                Vector3D soundPos = arrival ? JumpDestination : JumpOrigin;
                var localPlayer = MyAPIGateway.Session?.Player;
                if (localPlayer?.Character != null && PlayersInTransit.Contains(localPlayer) && MyAPIGateway.Session?.Camera != null)
                {
                    soundPos = MyAPIGateway.Session.Camera.Position;
                }

                emitter.SetPosition(soundPos);
                emitter.SetVelocity(Vector3.Zero);
                emitter.VolumeMultiplier = CalculateSpatialFleetVolumeScale(soundPos, arrival ? RecentArrivalEvents : RecentOriginEvents);
                emitter.PlaySound(soundPair, true);
            }
            catch (Exception ex)
            {
                MyLog.Default.Error("[Hyperspace] PlayJumpSound error: " + ex);
            }
        }

        private void InitTransitSound()
        {
            if (transitSound == null)
            {
                transitSound = new MyEntity3DSoundEmitter(null)
                {
                    CanPlayLoopSounds = true
                };
            }
        }

        private void StopSound()
        {
            if (sound != null && sound.IsPlaying)
                sound.StopSound(true);

            if (transitSound != null && transitSound.IsPlaying)
                transitSound.StopSound(true);

            CurrentSound = null;
        }

        public double GetMaxJumpDistance()
        {
            return MathHelper.Clamp(hostDrive?.ChargedRange() ?? 0.0, minJumpDistance, hardMaxJumpDistance);
        }

        public double GetCurrentManualDistance()
        {
            return minJumpDistance + ((hostDrive?.MaxJumpRange() ?? hardMaxJumpDistance) - minJumpDistance) * MathHelper.Clamp(jumpDistanceRatio, 0f, 1f);
        }

        public static void CalculateTransitProgress(double elapsedSeconds, double totalSeconds, double totalDistance, out float progress, out double speedMps, double accelSeconds = transitAccelSeconds, double decelSeconds = 0.5f)
        {
            if (totalSeconds <= 0.001 || totalDistance <= 0.0)
            {
                progress = 1.0f;
                speedMps = 0.0;
                return;
            }

            double ta = Math.Min(accelSeconds, totalSeconds * 0.45);
            double td = Math.Max(0.0, Math.Min(decelSeconds, totalSeconds * 0.45));
            double tEff = totalSeconds - (0.5 * (ta + td));
            if (tEff <= 0.001) tEff = totalSeconds;
            double vCruise = totalDistance / tEff;

            double tau = MathHelper.Clamp(elapsedSeconds, 0.0, totalSeconds);

            if (tau <= ta && ta > 0.0001)
            {
                double phase = (Math.PI * tau) / ta;
                double dist = 0.5 * (tau - (ta / Math.PI) * Math.Sin(phase)) * vCruise;
                progress = MathHelper.Clamp((float)(dist / totalDistance), 0f, 1f);
                speedMps = 0.5 * (1.0 - Math.Cos(phase)) * vCruise;
            }
            else if (td <= 0.0001 || tau < (totalSeconds - td))
            {
                double dist = (0.5 * ta * vCruise) + ((tau - ta) * vCruise);
                progress = MathHelper.Clamp((float)(dist / totalDistance), 0f, 1f);
                speedMps = vCruise;
            }
            else
            {
                double tauPrime = tau - (totalSeconds - td);
                double phase = (Math.PI * tauPrime) / td;
                double distCruise = (0.5 * ta * vCruise) + ((totalSeconds - td - ta) * vCruise);
                double distDecel = 0.5 * (tauPrime + (td / Math.PI) * Math.Sin(phase)) * vCruise;
                double dist = distCruise + distDecel;
                progress = MathHelper.Clamp((float)(dist / totalDistance), 0f, 1f);
                speedMps = 0.5 * (1.0 + Math.Cos(phase)) * vCruise;
            }

            if (tau >= totalSeconds)
            {
                progress = 1.0f;
                speedMps = 0.0;
            }
        }

        // Transit time for every jump, both drives and fleets: 2 s plus 1 s per 1,000 km.
        public static float CalculateJourneyTime(double distance)
        {
            return transitBaseSeconds + (float)(Math.Max(distance, 0.0) / 1000000.0);
        }

        public bool TryGetTargetCoordinates(IMyShipController cockpit, out Vector3D targetCoord, out double totalDistance)
        {
            targetCoord = Vector3D.Zero;
            totalDistance = 0;

            if (cockpit == null)
                return false;

            Vector3D shipPos = cockpit.WorldMatrix.Translation;

            if (mode == JumpMode.gpsWaypoint && SelectedGpsCoords.HasValue)
            {
                targetCoord = SelectedGpsCoords.Value;
                totalDistance = Vector3D.Distance(shipPos, targetCoord);
                return true;
            }
            else
            {
                totalDistance = GetCurrentManualDistance();
                targetCoord = shipPos + (cockpit.WorldMatrix.Forward * totalDistance);
                return true;
            }
        }

        private const int alignTicksTotal = 90;
        private MatrixD AlignFrom, AlignTo;
        private int alignTicks = -1;

        internal static MatrixD AlignedOrientation(MatrixD grid, MatrixD seat, Vector3D targetDir, Vector3D? targetUp)
        {
            Vector3D forward = Vector3D.Normalize(targetDir);
            Vector3D up = targetUp ?? seat.Up;
            up = up - forward * Vector3D.Dot(up, forward);
            if (up.LengthSquared() < 1e-9)
                up = Vector3D.CalculatePerpendicularVector(forward);
            MatrixD seatTarget = MatrixD.CreateWorld(Vector3D.Zero, forward, Vector3D.Normalize(up));
            MatrixD seatNow = seat.GetOrientation();
            MatrixD result = grid.GetOrientation() * MatrixD.Transpose(seatNow) * seatTarget;
            return result.GetOrientation();
        }

        internal static bool InNaturalGravity(Vector3D position)
        {
            float interference;
            return MyAPIGateway.Physics.CalculateNaturalGravityAt(position, out interference).LengthSquared() > 0.000001;
        }

        internal static bool InGravityWell(Vector3D position)
        {
            float interference;
            return MyAPIGateway.Physics.CalculateNaturalGravityAt(position, out interference).Length() / WarpSystem.earthGravity >= 0.15f;
        }

        internal static IMyShipController SeatOf(GridSystem gridSystem, long playerId)
        {
            if (playerId == 0L || gridSystem == null)
                return null;

            var found = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(found, p => p.IdentityId == playerId);
            var seat = found.Count > 0 ? found[0].Character?.Parent as IMyShipController : null;
            if (seat == null || seat is IMyRemoteControl || !seat.IsFunctional || !gridSystem.Contains((MyCubeGrid)seat.CubeGrid))
                return null;
            return seat;
        }

        internal static void CollectPlayersOnGrid(GridSystem gridSystem, List<IMyPlayer> players)
        {
            players.Clear();
            if (gridSystem?.gridGroup == null)
                return;

            var seated = new HashSet<long>();
            foreach (var grid in gridSystem.gridGroup)
            {
                foreach (var block in ((MyCubeGrid)grid).GetFatBlocks())
                {
                    var pilot = (block as IMyCockpit)?.Pilot ?? (block as IMyCryoChamber)?.Pilot;
                    if (pilot != null)
                        seated.Add(pilot.EntityId);
                }
            }

            if (seated.Count == 0)
                return;

            var online = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(online);
            foreach (var player in online)
            {
                if (player.Character != null && seated.Contains(player.Character.EntityId) && !players.Contains(player))
                    players.Add(player);
            }
        }

        internal static bool IsLocalPlayerOnboard(GridSystem gridSystem, List<IMyPlayer> players)
        {
            var localPlayer = MyAPIGateway.Utilities.IsDedicated ? null : MyAPIGateway.Session?.Player;
            if (localPlayer?.Character == null)
                return false;

            var seatGrid = (localPlayer.Character.Parent as VRage.Game.ModAPI.IMyCubeBlock)?.CubeGrid as MyCubeGrid;
            return (seatGrid != null && gridSystem != null && gridSystem.Contains(seatGrid)) || players.Contains(localPlayer);
        }

        private static readonly List<MyPlanet> PlanetCache = new List<MyPlanet>();
        private static readonly List<IMyVoxelBase> VoxelScratch = new List<IMyVoxelBase>();
        private static long planetCacheTick = long.MinValue;

        internal static List<MyPlanet> GetPlanets()
        {
            long now = WarpDriveSession.instance != null ? WarpDriveSession.instance.runtime : 0L;
            if (planetCacheTick != long.MinValue && now >= planetCacheTick && now - planetCacheTick < 120)
                return PlanetCache;

            PlanetCache.Clear();
            VoxelScratch.Clear();
            MyAPIGateway.Session.VoxelMaps.GetInstances(VoxelScratch);
            for (int i = 0; i < VoxelScratch.Count; i++)
            {
                var planet = VoxelScratch[i] as MyPlanet;
                if (planet != null)
                    PlanetCache.Add(planet);
            }
            VoxelScratch.Clear();
            planetCacheTick = now;
            return PlanetCache;
        }

        public static bool IsTrajectoryBlockedByPlanet(Vector3D start, Vector3D target, out string blockedPlanetName)
        {
            blockedPlanetName = null;
            Vector3D travelVec = target - start;
            double travelDist = travelVec.Length();
            if (travelDist <= 0.001) return false;
            Vector3D travelDir = travelVec / travelDist;

            var planets = GetPlanets();
            for (int p = 0; p < planets.Count; p++)
            {
                var planet = planets[p];
                if (planet == null || planet.MarkedForClose) continue;

                Vector3D planetCenter = planet.PositionComp.GetPosition();
                double safetyRadius = planet.HasAtmosphere ? planet.AtmosphereRadius : planet.MaximumRadius;

                Vector3D toCenter = planetCenter - start;
                double tca = Vector3D.Dot(toCenter, travelDir);

                if (tca < 0 || tca > travelDist) continue;

                double d2 = toCenter.LengthSquared() - (tca * tca);
                if (d2 < safetyRadius * safetyRadius)
                {
                    blockedPlanetName = planet.Generator?.FolderName ?? "Planet";
                    return true;
                }
            }
            return false;
        }

        public static bool IsTrajectoryInGravity(Vector3D start, Vector3D target, out string gravityPlanetName)
        {
            gravityPlanetName = null;
            Vector3D travelVec = target - start;
            double travelDist = travelVec.Length();
            Vector3D travelDir = travelDist > 0.001 ? travelVec / travelDist : Vector3D.Zero;

            var planets = GetPlanets();
            for (int p = 0; p < planets.Count; p++)
            {
                var planet = planets[p];
                if (planet == null || planet.MarkedForClose) continue;

                Vector3D planetCenter = planet.PositionComp.GetPosition();
                double t = travelDist > 0.001 ? Vector3D.Dot(planetCenter - start, travelDir) : 0.0;
                if (t < 0.0) t = 0.0;
                else if (t > travelDist) t = travelDist;

                if (InNaturalGravity(start + (travelDir * t)))
                {
                    gravityPlanetName = planet.Generator?.FolderName ?? "Planet";
                    return true;
                }
            }
            return false;
        }

        private long fleetLeaderOrLobby { get { return core.fleetLeaderOrLobby; } }

        public bool IsProximityDanger(MatrixD gridMatrix, MyCubeGrid warpGrid)
        {
            return core.IsProximityDanger(gridMatrix, warpGrid);
        }

        internal static bool TryAdjustDestinationForObstacles(GridSystem gridSystem, long myFleetLeader, Vector3D origin, Vector3D dir, double dist, out Vector3D safeDest, out double safeDist, double fleetMargin = 0.0, double minReach = 5000.0)
        {
            safeDest = origin + (dir * dist);
            safeDist = dist;
            bool adjusted = false;

            double shipRadius = gridSystem?.mainGrid?.PositionComp.WorldAABB.HalfExtents.AbsMax() ?? 50.0;
            double safetyBuffer = 500.0 + shipRadius + fleetMargin;
            double searchRadius = Math.Max(safetyBuffer * 4.0, minReach);

            long myGridId = gridSystem?.mainGrid?.EntityId ?? 0L;

            BoundingSphereD searchSphere = new BoundingSphereD(safeDest, searchRadius);
            List<IMyEntity> entities = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref searchSphere);

            List<BoundingBoxD> obstacleBoxes = new List<BoundingBoxD>();
            List<BoundingSphereD> safeZones = new List<BoundingSphereD>();

            if (entities != null && entities.Count > 0)
            {
                foreach (var ent in entities)
                {
                    if (ent == null || ent.MarkedForClose) continue;

                    var grid = ent as MyCubeGrid;
                    if (grid != null)
                    {
                        if (grid.EntityId == myGridId ||
                            (gridSystem != null && gridSystem.Contains(grid)) ||
                            (gridSystem?.mainGrid != null && MyAPIGateway.GridGroups.HasConnection(gridSystem.mainGrid, grid, GridLinkTypeEnum.Logical)))
                        {
                            continue;
                        }

                        if (myFleetLeader != 0L && (grid.EntityId == myFleetLeader || FleetJumpSystem.IsSameFleet(myGridId, grid.EntityId, myFleetLeader)))
                            continue;
                    }

                    var safeZone = ent as MySafeZone;
                    if (safeZone != null)
                    {
                        safeZones.Add(new BoundingSphereD(safeZone.PositionComp.GetPosition(), safeZone.Radius));
                        continue;
                    }

                    if (ent is MyCubeGrid)
                    {
                        obstacleBoxes.Add(ent.PositionComp.WorldAABB);
                    }
                    else if (ent is MyVoxelBase)
                    {
                        var voxel = ent as MyVoxelBase;
                        if (voxel is MyPlanet || voxel.RootVoxel is MyPlanet) continue;
                        obstacleBoxes.Add(ent.PositionComp.WorldAABB);
                    }
                }
            }

            VoxelScratch.Clear();
            MyAPIGateway.Session.VoxelMaps.GetInstances(VoxelScratch);
            foreach (var voxel in VoxelScratch)
            {
                if (voxel == null || voxel.MarkedForClose) continue;
                if (voxel is MyPlanet || (voxel as MyVoxelBase)?.RootVoxel is MyPlanet) continue;

                BoundingBoxD vBox = voxel.PositionComp.WorldAABB;
                if (vBox.Intersects(searchSphere))
                {
                    bool alreadyAdded = false;
                    for (int i = 0; i < obstacleBoxes.Count; i++)
                    {
                        if (Vector3D.DistanceSquared(obstacleBoxes[i].Center, vBox.Center) < 1.0)
                        {
                            alreadyAdded = true;
                            break;
                        }
                    }
                    if (!alreadyAdded)
                    {
                        obstacleBoxes.Add(vBox);
                    }
                }
            }
            VoxelScratch.Clear();

            foreach (var obstacleBox in obstacleBoxes)
            {
                BoundingBoxD box = fleetMargin > 0.0 ? obstacleBox.Inflate(fleetMargin) : obstacleBox;

                double rayBackDist = Math.Max(box.HalfExtents.AbsMax() * 2.0 + 1000.0, minReach);
                Vector3D rayStart = safeDest - (dir * rayBackDist);
                RayD localRay = new RayD(rayStart, dir);

                double? hit = box.Intersects(localRay);
                if (hit.HasValue)
                {
                    Vector3D hitPoint = rayStart + (dir * hit.Value);
                    Vector3D newArrival = hitPoint - (dir * safetyBuffer);
                    double newDist = Vector3D.Dot(newArrival - origin, dir);
                    if (newDist < safeDist && newDist > 0)
                    {
                        safeDist = newDist;
                        safeDest = newArrival;
                        adjusted = true;
                    }
                }
                else
                {
                    Vector3D closest = Vector3D.Clamp(safeDest, box.Min, box.Max);
                    double d = Vector3D.Distance(safeDest, closest);
                    if (d < safetyBuffer)
                    {
                        double tProj = Vector3D.Dot(closest - origin, dir);
                        if (tProj > 0)
                        {
                            Vector3D pProj = origin + (dir * tProj);
                            double dPerp = Vector3D.Distance(closest, pProj);
                            if (dPerp < safetyBuffer)
                            {
                                double forwardOffset = Math.Sqrt((safetyBuffer * safetyBuffer) - (dPerp * dPerp));
                                double newDist = tProj - forwardOffset;
                                if (newDist < safeDist && newDist > 0)
                                {
                                    safeDist = newDist;
                                    safeDest = origin + (dir * safeDist);
                                    adjusted = true;
                                }
                            }
                        }
                    }
                }
            }

            foreach (var zone in safeZones)
            {
                BoundingSphereD expandedZone = new BoundingSphereD(zone.Center, zone.Radius + safetyBuffer);
                double distToZone = Vector3D.Distance(safeDest, zone.Center);
                if (distToZone < (zone.Radius + safetyBuffer))
                {
                    double rayBackDist = Math.Max(zone.Radius * 2.0 + 1000.0, minReach);
                    Vector3D rayStart = safeDest - (dir * rayBackDist);
                    RayD localRay = new RayD(rayStart, dir);
                    double? hitZone = expandedZone.Intersects(localRay);
                    if (hitZone.HasValue)
                    {
                        Vector3D hitPoint = rayStart + (dir * hitZone.Value);
                        double newDist = Vector3D.Dot(hitPoint - origin, dir);
                        if (newDist < safeDist && newDist > 0)
                        {
                            safeDist = newDist;
                            safeDest = origin + (dir * safeDist);
                            adjusted = true;
                        }
                    }
                }
            }

            foreach (var claim in ArrivalClaims)
            {
                if (myGridId != 0L && claim.gridId == myGridId)
                    continue;

                if (myFleetLeader != 0L && (claim.fleetLeaderId == myFleetLeader || FleetJumpSystem.IsSameFleet(myGridId, claim.gridId, myFleetLeader)))
                    continue;

                double combinedBuffer = safetyBuffer + claim.safetyRadius;
                double d = Vector3D.Distance(safeDest, claim.Destination);
                double newDist = safeDist - (combinedBuffer - d) - 50.0;
                if (d < combinedBuffer && newDist > 0)
                {
                    safeDist = newDist;
                    safeDest = origin + (dir * safeDist);
                    adjusted = true;
                }
            }

            var worldPlanets = GetPlanets();
            for (int pi = 0; pi < worldPlanets.Count; pi++)
            {
                var planet = worldPlanets[pi];
                if (planet == null || planet.MarkedForClose) continue;

                Vector3D planetCenter = planet.PositionComp.GetPosition();
                Vector3D toCenter = planetCenter - origin;
                double tca = Vector3D.Dot(toCenter, dir);
                double d2 = toCenter.LengthSquared() - (tca * tca);
                double maxRadius = planet.MaximumRadius;

                if (d2 < maxRadius * maxRadius && tca > 0)
                {
                    double thc = Math.Sqrt(Math.Max(0.0, maxRadius * maxRadius - d2));
                    double tEntry = tca - thc;

                    if (tEntry < safeDist)
                    {
                        Vector3D testPoint = origin + (dir * Math.Max(0.0, Math.Min(tca, safeDist)));
                        Vector3D surfacePoint = planet.GetClosestSurfacePointGlobal(ref testPoint);
                        Vector3D groundNormal = Vector3D.Normalize(surfacePoint - planetCenter);
                        Vector3D safeArrival = surfacePoint + (groundNormal * safetyBuffer);

                        double newDist = Vector3D.Dot(safeArrival - origin, dir);
                        if (newDist > 0 && newDist < safeDist)
                        {
                            safeDist = newDist;
                            safeDest = origin + (dir * safeDist);
                            adjusted = true;
                        }
                    }
                }

                if ((safeDest - planetCenter).LengthSquared() >= (maxRadius + safetyBuffer) * (maxRadius + safetyBuffer))
                    continue;

                Vector3D surfAtDest = planet.GetClosestSurfacePointGlobal(ref safeDest);
                double distCenterAtDest = (safeDest - planetCenter).Length();
                double surfDistCenterAtDest = (surfAtDest - planetCenter).Length();
                double altitude = distCenterAtDest - surfDistCenterAtDest;

                if (altitude < safetyBuffer)
                {
                    Vector3D groundNorm = Vector3D.Normalize(surfAtDest - planetCenter);
                    Vector3D safeArrival = surfAtDest + (groundNorm * safetyBuffer);
                    double newDist = Vector3D.Dot(safeArrival - origin, dir);
                    if (newDist > 0 && newDist < safeDist)
                    {
                        safeDist = newDist;
                        safeDest = origin + (dir * safeDist);
                        adjusted = true;
                    }
                    else
                    {
                        safeDest = safeArrival;
                        safeDist = Vector3D.Distance(origin, safeDest);
                        adjusted = true;
                    }
                }
            }

            return adjusted;
        }

        public IMyShipController controlSeat { get { return core.controlSeat; } }

        public IMyShipController cockpit { get { return core.cockpit; } }

        public bool HasSeatedPilot()
        {
            return core.HasSeatedPilot();
        }

        public bool HasHumanPilot()
        {
            return core.HasHumanPilot();
        }

        public bool CanInitiateJump(long playerId = 0L, bool checkAlignment = true)
        {
            return core.CanInitiateJump(playerId);
        }

        public void TriggerJump(long playerId = 0L)
        {
            var mainGrid = gridSystem?.mainGrid;

            if (mainGrid != null && FleetJumpSystem.IsGridInFleet(mainGrid.EntityId))
            {
                FleetJumpSystem.CancelFleetJump(mainGrid.EntityId, playerId);
                return;
            }

            if (state == HyperState.idle)
            {
                if (hostDrive?.warpSystem != null && hostDrive.warpSystem.StopOtherDriveMode(this, playerId))
                    return;

                if (mainGrid != null)
                {
                    FleetJumpLobby lobby = FleetJumpSystem.GetLobbyForGrid(mainGrid.EntityId);
                    if (lobby != null)
                    {
                        FleetJumpSystem.JoinFleetJump(mainGrid, playerId, this);
                        return;
                    }
                }

                StartCharging(playerId);
            }
            else if (state == HyperState.charging || state == HyperState.holdingCharge || state == HyperState.countdown)
            {
                if (controlSeat != null && HyperspaceSystem.SeatOf(gridSystem, playerId) != controlSeat && hostDrive?.warpSystem != null)
                {
                    SendMessage(hostDrive.warpSystem.warnDriveInUseHUD, 3f, "Red", playerId);
                    return;
                }

                AbortJump("FS DRIVE SPOOLING DOWN - JUMP CANCELLED");
            }
        }

        public void EnterFleetChargingLoop(long playerId)
        {
            if (!canTransition) return;

            if (state != HyperState.idle) return;

            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            if (!CanInitiateJump(playerId, false)) return;

            triggeringPlayerId = playerId;
            emergencyDropped = false;
            isFleetHolding = true;
            fleetStaggerTicks = 0;
            chargeElapsedTicks = 0;
            holdElapsedTicks = 0;
            countdownElapsedTicks = 0;
            transitElapsedTicks = 0;
            core.ResetWatch();
            triggeredArrivalLeadFX = false;
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;

            AimFleetJump(cockpit, mainGrid);

            state = HyperState.charging;
            chargeElapsedTicks = 0;

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                PlaySound(WarpSound.FsdHyperCharge, 3f);
            }

            SendMessage("FLEET FS DRIVE CHARGING - HOLDING FORMATION...", 4f, "White", triggeringPlayerId);
        }

        private void AimFleetJump(IMyShipController cockpit, MyCubeGrid mainGrid)
        {
            MatrixD refMatrix = (cockpit != null) ? cockpit.WorldMatrix : mainGrid.WorldMatrix;
            JumpOrigin = mainGrid.PositionComp.GetPosition();
            Vector3D targetCoord;
            double totalDist;
            if (cockpit != null && TryGetTargetCoordinates(cockpit, out targetCoord, out totalDist))
            {
                jumpDistance = totalDist;
                if (mode == JumpMode.manualDistance)
                {
                    JumpDirection = refMatrix.Forward;
                    JumpDestination = JumpOrigin + (JumpDirection * jumpDistance);
                }
                else
                {
                    JumpDestination = targetCoord;
                    JumpDirection = Vector3D.Normalize(JumpDestination - JumpOrigin);
                }
            }
            else
            {
                JumpDirection = refMatrix.Forward;
                if (SelectedGpsCoords.HasValue)
                {
                    JumpDestination = SelectedGpsCoords.Value;
                    JumpDirection = Vector3D.Normalize(JumpDestination - JumpOrigin);
                    jumpDistance = Vector3D.Distance(JumpOrigin, JumpDestination);
                }
                else
                {
                    jumpDistance = GetCurrentManualDistance();
                    JumpDestination = JumpOrigin + (JumpDirection * jumpDistance);
                }
            }
        }

        public void RetargetFleetHold()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (!isFleetHolding || mainGrid == null)
                return;

            AimFleetJump(cockpit, mainGrid);
        }

        public void ExecuteFleetMemberJump(int staggerTicks, Vector3D relativeFormationOffset, Vector3D leaderJumpDirection = default(Vector3D), float syncJourneyDuration = 0f, long leaderGridId = 0L, MatrixD leaderDepartureOrientation = default(MatrixD), double leaderJumpDistance = 0.0)
        {
            if (!canTransition) return;

            isFleetHolding = false;
            fleetStaggerTicks = staggerTicks;
            fleetSynchronizedJourneyDuration = syncJourneyDuration;

            var cockpit = this.cockpit;
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            fleetLeaderGridId = (leaderGridId != 0L) ? leaderGridId : (staggerTicks == 0 ? mainGrid.EntityId : 0L);

            MatrixD depOrientation = (leaderDepartureOrientation != default(MatrixD)) ? leaderDepartureOrientation : mainGrid.WorldMatrix.GetOrientation();
            JumpOrientation = depOrientation;

            if (leaderJumpDistance > 1.0)
            {
                jumpDistance = leaderJumpDistance;
            }
            else if (jumpDistance < 1.0)
            {
                Vector3D targetCoord;
                double totalDist;
                if (cockpit != null && TryGetTargetCoordinates(cockpit, out targetCoord, out totalDist))
                {
                    jumpDistance = totalDist;
                }
            }

            JumpOrigin = mainGrid.PositionComp.GetPosition();

            double fleetDistance = jumpDistance;
            Vector3D fleetDirection, fleetDestination;
            FleetJumpSystem.FleetPath(JumpOrigin, depOrientation, leaderJumpDirection, relativeFormationOffset, mode, SelectedGpsCoords, ref fleetDistance, out fleetDirection, out fleetDestination);
            JumpDirection = fleetDirection;
            JumpDestination = fleetDestination;
            jumpDistance = fleetDistance;

            ResolveJumpObstacles();

            double shipRadius = mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax();
            RegisterClaim(mainGrid.EntityId, JumpDestination, 500.0 + shipRadius, fleetLeaderGridId);

            if (state == HyperState.idle)
            {
                state = HyperState.charging;
            }

            if (chargeElapsedTicks < chargeTotalTicks)
            {
                SendMessage("FLEET JUMP CONFIRMED - COMPLETING CHARGE...", 3f, "White", triggeringPlayerId);
            }
            else
            {
                Vector3D targetDir = JumpDirection.LengthSquared() > 0.001 
                    ? JumpDirection 
                    : Vector3D.Normalize(JumpDestination - mainGrid.PositionComp.GetPosition());
                double dot = MathHelper.Clamp(Vector3D.Dot(cockpit.WorldMatrix.Forward, targetDir), -1.0, 1.0);
                double angleDeg = MathHelper.ToDegrees(Math.Acos(dot));

                if (angleDeg <= alignmentToleranceDeg)
                    StartCountdown(staggerTicks);
                else
                    EnterHoldingCharge();
            }
        }

        public void StartCharging(long playerId = 0L)
        {
            if (!canTransition) return;

            if (state != HyperState.idle) return;

            hostDrive?.MWhPerKm(true);
            if (!CanInitiateJump(playerId, false)) return;

            triggeringPlayerId = playerId;
            chargeElapsedTicks = 0;
            holdElapsedTicks = 0;
            countdownElapsedTicks = 0;
            transitElapsedTicks = 0;
            core.ResetWatch();
            triggeredArrivalLeadFX = false;
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;

            JumpOrigin = core.TargetOrigin;
            JumpDestination = core.TargetDestination;
            JumpDirection = core.TargetDirection;
            jumpDistance = core.targetDistance;

            if (core.targetClearance)
                SendMessage(core.Text(JumpText.clearance), 4f, "White", triggeringPlayerId);

            emergencyDropped = false;
            if (mode == JumpMode.gpsWaypoint)
                EnterAlignWait();
            else
                BeginCharge();
        }

        private void EnterAlignWait()
        {
            if (!canTransition) return;

            state = HyperState.holdingCharge;
            holdElapsedTicks = 0;
            chargeElapsedTicks = 0;
            countdownElapsedTicks = 0;

            SendMessage("ALIGN WITH TARGET TO INITIATE CHARGE", 4f, "Red", triggeringPlayerId);
        }

        private void BeginCharge()
        {
            if (!canTransition) return;

            state = HyperState.charging;
            chargeElapsedTicks = 0;

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                PlaySound(WarpSound.FsdHyperCharge, 3f);
            }

            SendMessage("FS DRIVE CHARGING...", 3f, "White", triggeringPlayerId);
        }

        private void CollapseCharge()
        {
            if (!canTransition) return;

            state = HyperState.holdingCharge;
            holdElapsedTicks = 0;
            chargeElapsedTicks = 0;
            countdownElapsedTicks = 0;
            countdownTotalTicks = (long)(countdownSeconds * 60f);
            alignTicks = -1;

            StopChargeParticles();
            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                PlaySound(WarpSound.SpoolDown, 3f);
            }
            core.Fizzle(triggeringPlayerId);

            SendMessage("ALIGNMENT LOST - CHARGE COLLAPSED", 4f, "Red", triggeringPlayerId);
        }


        private void UpdateChargingTick()
        {
            var warpSys = hostDrive?.warpSystem;
            var mainGrid = gridSystem?.mainGrid;
            if (warpSys == null || mainGrid == null) return;

            string hazard = core.Hazard(JumpPhase.charge, chargeElapsedTicks);
            if (hazard != null)
            {
                AbortJump(hazard);
                return;
            }

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                sound?.SetPosition(mainGrid.PositionComp.GetPosition());
                UpdateChargeParticles();
            }

            bool isFleet = (mainGrid != null && FleetJumpSystem.IsGridInFleet(mainGrid.EntityId)) || isFleetHolding || fleetStaggerTicks > 0 || fleetLeaderGridId != 0L;

            if (mode == JumpMode.manualDistance && !isFleet)
            {
                var curCockpit = cockpit;
                if (curCockpit != null)
                {
                    JumpOrigin = mainGrid.PositionComp.GetPosition();
                    JumpDirection = curCockpit.WorldMatrix.Forward;
                    JumpDestination = JumpOrigin + (JumpDirection * jumpDistance);

                    if (chargeElapsedTicks % 60 == 0 && chargeElapsedTicks > 0)
                    {
                        string blocked = core.PlanetAbort(JumpOrigin, JumpDestination);
                        if (blocked != null)
                        {
                            AbortJump(blocked);
                            return;
                        }
                    }
                }
            }
            else if (mode == JumpMode.gpsWaypoint && !isFleet)
            {
                var curCockpit = cockpit;
                if (curCockpit != null)
                {
                    JumpOrigin = mainGrid.PositionComp.GetPosition();
                    JumpDirection = Vector3D.Normalize(JumpDestination - JumpOrigin);
                    if (HyperdriveSystem.AngleTo(curCockpit, JumpDirection) > alignmentBreakDeg)
                    {
                        CollapseCharge();
                        return;
                    }
                }
            }

            chargeElapsedTicks++;

            if (isFleetHolding)
            {
                FleetJumpSystem.UpdateFleetDroneAutoSteer(this);
            }

            if (chargeElapsedTicks >= chargeTotalTicks)
            {
                if (isFleetHolding)
                {
                    var curCockpit = this.cockpit;
                    MatrixD refMatrix = (curCockpit != null) ? curCockpit.WorldMatrix : mainGrid.WorldMatrix;

                    Vector3D targetDir;
                    if (JumpOrientation != default(MatrixD))
                    {
                        targetDir = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : JumpOrientation.Forward;
                    }
                    else
                    {
                        var lobby = FleetJumpSystem.GetLobbyForGrid(mainGrid.EntityId);
                        if (lobby != null)
                        {
                            targetDir = (lobby.mode == JumpMode.gpsWaypoint && lobby.TargetGpsCoords.HasValue)
                                ? Vector3D.Normalize(lobby.TargetGpsCoords.Value - refMatrix.Translation)
                                : lobby.DepartureOrientation.Forward;
                        }
                        else
                        {
                            targetDir = JumpDirection.LengthSquared() > 0.001 
                                ? JumpDirection 
                                : (JumpDestination != Vector3D.Zero ? Vector3D.Normalize(JumpDestination - refMatrix.Translation) : refMatrix.Forward);
                        }
                    }

                    double dot = MathHelper.Clamp(Vector3D.Dot(refMatrix.Forward, targetDir), -1.0, 1.0);

                    if (!MyAPIGateway.Utilities.IsDedicated && sound != null && !sound.IsPlaying)
                    {
                        CurrentSound = null;
                        PlaySound(WarpSound.HoldCharge, 4f);
                    }
                    return;
                }

                var cockpit = this.cockpit;
                if (cockpit == null)
                {
                    AbortJump("COCKPIT LOST");
                    return;
                }

                if (!isFleet)
                {
                    StartCountdown(fleetStaggerTicks);
                }
                else
                {
                    Vector3D targetDir = (isFleet && JumpOrientation != default(MatrixD))
                        ? (JumpDirection.LengthSquared() > 0.001 ? JumpDirection : JumpOrientation.Forward)
                        : (JumpDirection.LengthSquared() > 0.001 ? JumpDirection : Vector3D.Normalize(JumpDestination - cockpit.WorldMatrix.Translation));
                    double dot = MathHelper.Clamp(Vector3D.Dot(cockpit.WorldMatrix.Forward, targetDir), -1.0, 1.0);
                    double angleDeg = MathHelper.ToDegrees(Math.Acos(dot));

                    if (angleDeg <= alignmentToleranceDeg)
                        StartCountdown(fleetStaggerTicks);
                    else
                        EnterHoldingCharge();
                }
            }
        }

        private void EnterHoldingCharge()
        {
            if (!canTransition) return;

            state = HyperState.holdingCharge;
            holdElapsedTicks = 0;

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                PlaySound(WarpSound.HoldCharge, 4f);
            }

            SendMessage("ALIGN WITH TARGET | FS DRIVE HOLDING CHARGE", 3f, "Red", triggeringPlayerId);
        }

        private void UpdateHoldingChargeTick()
        {
            var warpSys = hostDrive?.warpSystem;
            var mainGrid = gridSystem?.mainGrid;
            if (warpSys == null || mainGrid == null) return;

            string hazard = core.Hazard(JumpPhase.wait, holdElapsedTicks);
            if (hazard != null)
            {
                AbortJump(hazard);
                return;
            }

            var cockpit = this.cockpit;
            bool isFleet = isFleetJump;

            if (!isFleet)
            {
                JumpOrigin = mainGrid.PositionComp.GetPosition();
                JumpDirection = Vector3D.Normalize(JumpDestination - JumpOrigin);
            }
            else if (!MyAPIGateway.Utilities.IsDedicated)
            {
                sound?.SetPosition(mainGrid.PositionComp.GetPosition());
                UpdateChargeParticles();

                if (sound != null && !sound.IsPlaying)
                {
                    CurrentSound = null;
                    PlaySound(WarpSound.HoldCharge, 4f);
                }
            }

            Vector3D targetDir = (isFleet && JumpOrientation != default(MatrixD))
                ? (JumpDirection.LengthSquared() > 0.001 ? JumpDirection : JumpOrientation.Forward)
                : (JumpDirection.LengthSquared() > 0.001 ? JumpDirection : Vector3D.Normalize(JumpDestination - cockpit.WorldMatrix.Translation));
            double dot = MathHelper.Clamp(Vector3D.Dot(cockpit.WorldMatrix.Forward, targetDir), -1.0, 1.0);
            double angleDeg = MathHelper.ToDegrees(Math.Acos(dot));

            holdElapsedTicks++;

            if (angleDeg <= alignmentToleranceDeg)
            {
                if (isFleet)
                    StartCountdown(fleetStaggerTicks);
                else
                    BeginCharge();
            }
        }

        private void StartCountdown(int extraStaggerTicks = 0)
        {
            if (!canTransition) return;

            state = HyperState.countdown;
            countdownElapsedTicks = 0;

            countdownTotalTicks = (long)(countdownSeconds * 60f) + extraStaggerTicks;

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                PlaySound(WarpSound.EngagingHyperspace, 4f);
                StopChargeParticles();
                StartCountdownParticles();
            }

            if (mode == JumpMode.manualDistance)
                SendMessage("FS DRIVE ENGAGING IN 5...", 1f, "White", triggeringPlayerId);
            else
                SendMessage("ALIGNMENT LOCKED - ENGAGING IN 5...", 1f, "White", triggeringPlayerId);
        }

        private void UpdateCountdownTick()
        {
            var warpSys = hostDrive?.warpSystem;
            var mainGrid = gridSystem?.mainGrid;
            if (warpSys == null || mainGrid == null) return;

            string hazard = core.Hazard(JumpPhase.runUp, countdownElapsedTicks);
            if (hazard != null)
            {
                AbortJump(hazard);
                return;
            }

            var cockpit = this.cockpit;
            bool isFleet = isFleetJump;

            if (mode == JumpMode.manualDistance && !isFleet)
            {
                var curCockpit = this.cockpit;
                if (curCockpit != null)
                {
                    JumpOrigin = mainGrid.PositionComp.GetPosition();
                    JumpDirection = curCockpit.WorldMatrix.Forward;
                    JumpDestination = JumpOrigin + (JumpDirection * jumpDistance);

                    if (countdownElapsedTicks % 30 == 0)
                    {
                        string blocked = core.PlanetAbort(JumpOrigin, JumpDestination);
                        if (blocked != null)
                        {
                            AbortJump(blocked);
                            return;
                        }
                    }
                }
            }
            else
            {
                if (!isFleet)
                {
                    JumpOrigin = mainGrid.PositionComp.GetPosition();
                    JumpDirection = Vector3D.Normalize(JumpDestination - JumpOrigin);
                }

                Vector3D targetDir;

                if (isFleet && JumpOrientation != default(MatrixD))
                {
                    targetDir = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : JumpOrientation.Forward;
                }
                else
                {
                    targetDir = JumpDirection.LengthSquared() > 0.001 
                        ? JumpDirection 
                        : Vector3D.Normalize(JumpDestination - cockpit.WorldMatrix.Translation);
                }

                double dot = MathHelper.Clamp(Vector3D.Dot(cockpit.WorldMatrix.Forward, targetDir), -1.0, 1.0);
                double angleDeg = MathHelper.ToDegrees(Math.Acos(dot));

                if (angleDeg > alignmentBreakDeg)
                {
                    if (isFleet)
                    {
                    countdownElapsedTicks = 0;
                    EnterHoldingCharge();
                    }
                    else
                    {
                        CollapseCharge();
                    }
                    return;
                }
            }

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                sound?.SetPosition(mainGrid.PositionComp.GetPosition());
                UpdateChargeParticles();
            }

            countdownElapsedTicks++;

            if (countdownElapsedTicks >= countdownTotalTicks)
            {
                alignTicks = -1;
                if (mode == JumpMode.gpsWaypoint || isFleet)
                {
                    Vector3D targetDir = (isFleet && JumpOrientation != default(MatrixD))
                        ? (JumpDirection.LengthSquared() > 0.001 ? JumpDirection : JumpOrientation.Forward)
                        : (JumpDirection.LengthSquared() > 0.001 ? JumpDirection : Vector3D.Normalize(JumpDestination - cockpit.WorldMatrix.Translation));

                    Vector3D? targetUp = (isFleet && JumpOrientation != default(MatrixD)) ? (Vector3D?)JumpOrientation.Up : null;

                    AlignTo = AlignedOrientation(mainGrid.WorldMatrix, cockpit.WorldMatrix, targetDir, targetUp);
                    AlignFrom = mainGrid.WorldMatrix.GetOrientation();
                    alignTicks = 0;
                    JumpOrientation = AlignTo;
                }

                EnterHyperspace();
            }
        }

        private bool abortInProgress;

        public void AbortJump(string reason = "FS DRIVE JUMP ABORTED")
        {
            if (abortInProgress)
                return;

            abortInProgress = true;
            try
            {
                AbortJumpOnce(reason);
            }
            finally
            {
                abortInProgress = false;
            }
        }

        private void AbortJumpOnce(string reason)
        {
            if (!canTransition) return;

            hostDrive?.warpSystem?.WatchOccupants(false);
            emergencyDropped = false;
            hyperdiction = null;
            var mainGrid = gridSystem?.mainGrid;
            long gridId = mainGrid?.EntityId ?? 0L;

            if (gridId != 0L && FleetJumpSystem.IsGridInFleet(gridId))
            {
                FleetJumpSystem.CancelFleetJump(gridId, triggeringPlayerId);
            }

            state = HyperState.idle;
            chargeElapsedTicks = 0;
            holdElapsedTicks = 0;
            countdownElapsedTicks = 0;
            isFleetHolding = false;
            fleetStaggerTicks = 0;
            fleetSynchronizedJourneyDuration = 0f;
            fleetLeaderGridId = 0L;
            triggeredArrivalLeadFX = false;

            if (mainGrid != null)
            {
                UnregisterClaim(mainGrid.EntityId);
                FleetJumpSystem.UnregisterFleetGrid(mainGrid.EntityId);
            }

            StopChargeParticles();
            StopTunnelParticle();
            StopArrivalTrailParticle();
            StopSound();

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                PlaySound(WarpSound.SpoolDown, 3f);
            }
            core.Fizzle(triggeringPlayerId);
            core.Restabilize();

            SendMessage(reason, 5f, "Red", triggeringPlayerId);
        }

        private long stateElapsedTicks
        {
            get
            {
                switch (state)
                {
                    case HyperState.charging: return chargeElapsedTicks;
                    case HyperState.holdingCharge: return holdElapsedTicks;
                    case HyperState.countdown: return countdownElapsedTicks;
                    case HyperState.active: return transitElapsedTicks;
                    default: return 0L;
                }
            }
        }

        private void BroadcastState()
        {
            stateDirty = false;
            if (!MyAPIGateway.Multiplayer.IsServer || !MyAPIGateway.Multiplayer.MultiplayerActive || hostDrive?.block == null)
                return;

            var msg = new HyperspaceStateMessage
            {
                entityId = hostDrive.block.EntityId,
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
                totalTicks = state == HyperState.active ? transitTotalTicks : state == HyperState.countdown ? countdownTotalTicks : 0L,
                AlignFromForward = AlignFrom.Forward,
                AlignFromUp = AlignFrom.Up,
                alignTicks = alignTicks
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
                mode = (JumpMode)msg.mode;
                jumpDistanceRatio = msg.jumpDistanceRatio;
                SelectedGpsCoords = msg.hasGpsCoords ? (Vector3D?)msg.GpsCoords : null;
                selectedGpsName = msg.gpsName ?? string.Empty;
                fleetLeaderGridId = msg.fleetLeaderGridId;
                isFleetHolding = msg.fleetHolding;
                triggeringPlayerId = msg.triggeringPlayerId;

                var target = (HyperState)msg.state;
                if (target != state)
                {
                    switch (target)
                    {
                        case HyperState.charging:
                            if (state == HyperState.idle || state == HyperState.holdingCharge)
                            {
                                state = HyperState.charging;
                                if (!MyAPIGateway.Utilities.IsDedicated)
                                    PlaySound(WarpSound.FsdHyperCharge, 3f);
                            }
                            break;
                        case HyperState.holdingCharge:
                            if (isFleetJump)
                                EnterHoldingCharge();
                            else if (state != HyperState.idle)
                                CollapseCharge();
                            break;
                        case HyperState.countdown:
                            StartCountdown();
                            break;
                        case HyperState.active:
                            JumpOrigin = msg.Origin;
                            JumpDestination = msg.Destination;
                            JumpDirection = msg.Direction;
                            jumpDistance = msg.distance;
                            EnterHyperspace();
                            break;
                        case HyperState.idle:
                            if (msg.emergency && state != HyperState.idle)
                                EmergencyDrop();
                            else if (state == HyperState.active)
                                ExitHyperspace();
                            else
                                AbortJump();
                            break;
                    }
                }

                JumpOrigin = msg.Origin;
                JumpDestination = msg.Destination;
                JumpDirection = msg.Direction;
                jumpDistance = msg.distance;
                if (msg.OrientationForward.LengthSquared() > 0.5 && msg.OrientationUp.LengthSquared() > 0.5)
                    JumpOrientation = MatrixD.CreateWorld(Vector3D.Zero, msg.OrientationForward, msg.OrientationUp);
                alignTicks = msg.alignTicks;
                if (msg.AlignFromForward.LengthSquared() > 0.5 && msg.AlignFromUp.LengthSquared() > 0.5)
                    AlignFrom = MatrixD.CreateWorld(Vector3D.Zero, msg.AlignFromForward, msg.AlignFromUp);
                AlignTo = JumpOrientation;

                state = target;
                switch (target)
                {
                    case HyperState.charging: chargeElapsedTicks = msg.elapsedTicks; break;
                    case HyperState.holdingCharge: holdElapsedTicks = msg.elapsedTicks; break;
                    case HyperState.countdown: countdownElapsedTicks = msg.elapsedTicks; if (msg.totalTicks > 0) countdownTotalTicks = msg.totalTicks; break;
                    case HyperState.active: transitElapsedTicks = msg.elapsedTicks; if (msg.totalTicks > 0) transitTotalTicks = msg.totalTicks; break;
                }
            }
            finally
            {
                applyingServerState = false;
                stateDirty = false;
            }
        }

        public void UpdateSimulationTick()
        {
            if (stateDirty)
                BroadcastState();

            if (core.BlackoutEnded())
                SendMessage("POWER RESTORED", 3f, "White", triggeringPlayerId);

            switch (state)
            {
                case HyperState.charging:
                    UpdateChargingTick();
                    break;
                case HyperState.holdingCharge:
                    UpdateHoldingChargeTick();
                    break;
                case HyperState.countdown:
                    UpdateCountdownTick();
                    break;
                case HyperState.active:
                    UpdateTransitTick();
                    break;
            }
        }

        private static readonly List<IMyCubeGrid> PoseGroupScratch = new List<IMyCubeGrid>();
        private static readonly List<KeyValuePair<MyCubeGrid, MatrixD>> PoseTargetsScratch = new List<KeyValuePair<MyCubeGrid, MatrixD>>();

        public static void TeleportWithRotation(MyCubeGrid mainGrid, MatrixD pose)
        {
            MatrixD before = mainGrid.WorldMatrix;

            PoseGroupScratch.Clear();
            PoseTargetsScratch.Clear();
            MyAPIGateway.GridGroups.GetGroup(mainGrid, GridLinkTypeEnum.Physical, PoseGroupScratch);
            if (!PoseGroupScratch.Contains(mainGrid))
                PoseGroupScratch.Add(mainGrid);

            MatrixD inverse = MatrixD.Invert(before);
            for (int i = 0; i < PoseGroupScratch.Count; i++)
            {
                var g = PoseGroupScratch[i] as MyCubeGrid;
                if (g == null || g.MarkedForClose) continue;
                PoseTargetsScratch.Add(new KeyValuePair<MyCubeGrid, MatrixD>(g, g.WorldMatrix * inverse * pose));
            }

            mainGrid.Teleport(pose);

            for (int i = 0; i < PoseTargetsScratch.Count; i++)
            {
                var g = PoseTargetsScratch[i].Key;
                if (g.MarkedForClose) continue;
                g.WorldMatrix = PoseTargetsScratch[i].Value;
            }

            PoseGroupScratch.Clear();
            PoseTargetsScratch.Clear();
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
            hyperdictionLeadFxSpawned = false;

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

            SendMessage("FRAME SHIFT ANOMALY - HYPERDICTION DETECTED", 6f, "Red", triggeringPlayerId);
            return true;
        }

        public void AbortHyperdiction()
        {
            var seq = hyperdiction;
            var mainGrid = gridSystem?.mainGrid;
            if (seq == null || seq.isRecovering || mainGrid == null)
                return;

            long remainingTicks = Math.Max(0L, transitTotalTicks - transitElapsedTicks);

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

            transitElapsedTicks = 0;
            transitTotalTicks = Math.Max(remainingTicks, 180L);
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;
            triggeredArrivalLeadFX = false;

            seq.recoverStartTick = seq.elapsedTicks;

            if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                hyperdictionSound.StopSound(false);

            SendMessage("HYPERDICTION FIELD COLLAPSED - RESUMING TRANSIT", 4f, "White", triggeringPlayerId);
        }

        public void HyperdictionDrop()
        {
            if (hyperdiction == null)
                return;

            HyperdictionRules.StartLockout(gridSystem?.mainGrid);
            EmergencyDrop("FS DRIVE FAILURE - HYPERDICTION CONDUIT COLLAPSE", HyperdictionRules.aftermathSeconds);
            hostDrive?.warpSystem?.MaxOutHeat(hostDrive);
        }

        private void ZeroTransitVelocities(MyCubeGrid mainGrid)
        {
            var connectedGrids = gridSystem?.gridGroup;
            if (connectedGrids != null)
            {
                foreach (var g in connectedGrids)
                {
                    ZeroVelocity(g?.Physics as VRage.Game.Components.MyPhysicsComponentBase);
                }
            }
            else
            {
                ZeroVelocity(mainGrid.Physics);
            }
        }

        private static void ZeroVelocity(VRage.Game.Components.MyPhysicsComponentBase physics)
        {
            if (physics == null)
                return;
            if (physics.LinearVelocity != Vector3.Zero)
                physics.LinearVelocity = Vector3.Zero;
            if (physics.AngularVelocity != Vector3.Zero)
                physics.AngularVelocity = Vector3.Zero;
        }

        private void UpdateHyperdictionTick(MyCubeGrid mainGrid)
        {
            var seq = hyperdiction;
            seq.elapsedTicks++;
            int tick = seq.elapsedTicks;

            Vector3D center;
            MatrixD pose = seq.EvaluatePose(tick, out center);

            if (isAuthorityMachine)
            {
                TeleportWithRotation(mainGrid, pose);
            }

            ZeroTransitVelocities(mainGrid);

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                {
                    hyperdictionSound.SetPosition(MyAPIGateway.Session?.Camera?.Position ?? center);
                    hyperdictionSound.SetVelocity(Vector3.Zero);
                }

                if (!hyperdictionLeadFxSpawned && tick >= HyperdictionSequence.totalTicks - 30)
                {
                    hyperdictionLeadFxSpawned = true;
                    if (MyAPIGateway.Session?.Camera != null && Vector3D.DistanceSquared(seq.DropPos, MyAPIGateway.Session.Camera.Position) < 50000.0 * 50000.0)
                    {
                        var iGrid = mainGrid as IMyCubeGrid;
                        float gridWidth = iGrid.LocalAABB.Width > iGrid.LocalAABB.Height ? iGrid.LocalAABB.Width : iGrid.LocalAABB.Height;
                        float scale = (mainGrid.GridSizeEnum == MyCubeSize.Large)
                            ? MathHelper.Clamp(gridWidth / 15f, 1.5f, 5.0f)
                            : MathHelper.Clamp(gridWidth / 8f, 0.8f, 2.5f);
                        SpawnGlobalArrivalLeadFX(seq.DropPos, seq.CatchDirection, scale, 20000f);
                    }
                }
            }

            UpdateTransitClientFX(center, seq.ShakeAt(tick), false);

            if (tick >= HyperdictionSequence.totalTicks)
            {
                if (isAuthorityMachine)
                    HyperdictionSession.instance?.OnSequenceComplete(this);
                else if (tick >= HyperdictionSequence.totalTicks + 120)
                    HyperdictionDrop();
            }
        }

        public void EmergencyDrop(string reason = "EMERGENCY DROP - CONDUIT COLLAPSED", double blackoutSeconds = 5.0)
        {
            if (!canTransition) return;

            hostDrive?.warpSystem?.WatchOccupants(false);
            emergencyDropped = true;
            hostDrive?.warpSystem?.GyroNerfer(false);
            HyperspaceSunManager.instance.ReleaseSuppression(this, true);
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            core.AddJumpHeat(jumpDistance, false);

            state = HyperState.idle;
            transitElapsedTicks = 0;
            chargeElapsedTicks = 0;
            holdElapsedTicks = 0;
            countdownElapsedTicks = 0;
            core.ResetWatch();
            isFleetHolding = false;
            fleetStaggerTicks = 0;
            fleetSynchronizedJourneyDuration = 0f;
            triggeredArrivalLeadFX = false;
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;

            hyperdiction = null;
            hyperdictionLeadFxSpawned = false;
            if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                hyperdictionSound.StopSound(false);

            UnregisterClaim(mainGrid.EntityId);
            FleetJumpSystem.UnregisterFleetGrid(mainGrid.EntityId);
            fleetLeaderGridId = 0L;

            PlayersInTransit.Clear();

            StopChargeParticles();
            StopTunnelParticle();
            StopArrivalTrailParticle();
            StopSound();

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                SpawnJumpArrivalFX(mainGrid.PositionComp.WorldAABB.Center);
                PlaySound(WarpSound.EmergencyDropSound);
            }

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
                        mainGrid.Teleport(safeMatrix);
                    }
                }
            }

            core.DropPhysics(blackoutSeconds);

            SendMessage(reason, 5f, "Red", triggeringPlayerId);
        }

        public void EnterHyperspace()
        {
            if (!canTransition) return;

            hostDrive?.warpSystem?.WatchOccupants(true);
            hostDrive?.warpSystem?.GyroNerfer(true, 0f);
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            bool isFleet = (mainGrid != null && FleetJumpSystem.IsGridInFleet(mainGrid.EntityId)) || fleetStaggerTicks > 0 || fleetLeaderGridId != 0L;

            if (mode == JumpMode.manualDistance && !isFleet)
            {
                var curCockpit = cockpit;
                if (curCockpit != null)
                {
                    JumpOrigin = mainGrid.PositionComp.GetPosition();
                    JumpDirection = curCockpit.WorldMatrix.Forward;
                    JumpDestination = JumpOrigin + (JumpDirection * jumpDistance);
                }
            }

            ResolveJumpObstacles();

            if (isAuthorityMachine)
            {
                string refused = core.Enter(JumpOrigin, JumpDestination, jumpDistance);
                if (refused != null)
                {
                    AbortJump(refused);
                    return;
                }
            }

            state = HyperState.active;
            transitElapsedTicks = 0;
            core.ResetWatch();

            if (alignTicks < 0 && (!isFleet || JumpOrientation == default(MatrixD)))
            {
                JumpOrientation = mainGrid.WorldMatrix.GetOrientation();
            }

            string powerFailure = isAuthorityMachine ? core.EntryPowerFailure() : null;
            if (powerFailure != null)
            {
                state = HyperState.idle;
                EmergencyDrop(powerFailure);
                return;
            }
            if (fleetSynchronizedJourneyDuration > 0f)
                journeyDuration = fleetSynchronizedJourneyDuration;
            else
                journeyDuration = CalculateJourneyTime(jumpDistance);
            transitTotalTicks = (long)(journeyDuration * 60f);
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;

            double shipRadius = mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax();
            RegisterClaim(mainGrid.EntityId, JumpDestination, 500.0 + shipRadius, fleetLeaderGridId);

            if (mainGrid.Physics != null)
                mainGrid.Physics.ClearSpeed();

            HyperspaceSystem.CollectPlayersOnGrid(gridSystem, PlayersInTransit);

            StopChargeParticles();
            StartTunnelParticle();

            var iGrid = mainGrid as IMyCubeGrid;
            float gridWidth = iGrid != null && iGrid.LocalAABB.Width > iGrid.LocalAABB.Height ? iGrid.LocalAABB.Width : (iGrid != null ? iGrid.LocalAABB.Height : 10f);
            float scale = (mainGrid.GridSizeEnum == MyCubeSize.Large)
                ? MathHelper.Clamp(gridWidth / 15f, 1.5f, 5.0f)
                : MathHelper.Clamp(gridWidth / 8f, 0.8f, 2.5f);
            double avgSpeedMps = jumpDistance / Math.Max(0.5, (double)journeyDuration);
            triggeredArrivalLeadFX = false;

            if (MyAPIGateway.Multiplayer.IsServer && !MyAPIGateway.Utilities.IsDedicated)
            {
                SpawnJumpOriginFX(scale, (float)avgSpeedMps);
                PlayJumpSound(WarpSound.HyperspaceJump, false);
            }

            if (MyAPIGateway.Multiplayer.IsServer || MyAPIGateway.Utilities.IsDedicated)
            {
                var fxMsg = new HyperspaceFXMessage
                {
                    Position = JumpOrigin != Vector3D.Zero ? JumpOrigin : mainGrid.WorldMatrix.Translation,
                    Direction = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : mainGrid.WorldMatrix.Forward,
                    scale = scale,
                    speed = (float)avgSpeedMps,
                    isArrival = false,
                    isArrivalLead = false
                };
                byte[] fxData = MyAPIGateway.Utilities.SerializeToBinary(fxMsg);
                MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.hyperspaceFXPacket, fxData);
            }
        }

        public void UpdateTransitTick()
        {
            hostDrive?.warpSystem?.HoldOccupantAir();
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null || state != HyperState.active) return;

            if (hyperdiction != null && !hyperdiction.isRecovering)
            {
                UpdateHyperdictionTick(mainGrid);
                return;
            }

            transitElapsedTicks++;

            double elapsedSec = (double)transitElapsedTicks / 60.0;
            double totalSec = (double)transitTotalTicks / 60.0;

            float t;
            double speedMps;
            CalculateTransitProgress(elapsedSec, totalSec, jumpDistance, out t, out speedMps);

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

            string failure = isAuthorityMachine ? core.TransitFailure(transitElapsedTicks, currentPos, true) : null;
            if (failure != null)
            {
                EmergencyDrop(failure);
                    return;
                }

            currentTransitSpeed = speedMps / 1000.0;

            MatrixD currentMatrix = JumpOrientation;
            currentMatrix.Translation = currentPos;

            float shakeMagnitude = CalculateCurrentShake(transitElapsedTicks, transitTotalTicks);
            if (hyperdiction != null)
            {
                hyperdiction.elapsedTicks++;
                currentMatrix = hyperdiction.ApplyOffsets(currentMatrix, hyperdiction.elapsedTicks);
                shakeMagnitude = Math.Max(shakeMagnitude, hyperdiction.ShakeAt(hyperdiction.elapsedTicks));
                if (hyperdiction.recoveryComplete)
                    hyperdiction = null;
            }

            bool aligning = alignTicks >= 0 && alignTicks < alignTicksTotal && hyperdiction == null;
            if (aligning)
            {
                alignTicks++;
                double turned = (double)alignTicks / alignTicksTotal;
                turned = turned * turned * (3.0 - 2.0 * turned);
                QuaternionD from = QuaternionD.CreateFromForwardUp(AlignFrom.Forward, AlignFrom.Up);
                QuaternionD to = QuaternionD.CreateFromForwardUp(AlignTo.Forward, AlignTo.Up);
                currentMatrix = MatrixD.CreateFromQuaternion(QuaternionD.Slerp(from, to, turned));
                currentMatrix.Translation = currentPos;
            }

            long perf = FsdPerf.Begin();
            if (MyAPIGateway.Multiplayer.IsServer || MyAPIGateway.Utilities.IsDedicated)
            {
                if (hyperdiction != null || aligning)
                    TeleportWithRotation(mainGrid, currentMatrix);
                else
                    mainGrid.Teleport(currentMatrix);
            }
            FsdPerf.End(FsdPerf.Section.transitMove, perf);

            perf = FsdPerf.Begin();
            ZeroTransitVelocities(mainGrid);
            FsdPerf.End(FsdPerf.Section.transitZero, perf);

            perf = FsdPerf.Begin();
            UpdateTransitClientFX(currentPos, shakeMagnitude, true);
            FsdPerf.End(FsdPerf.Section.transitFx, perf);

            double avgTransitSpeedMps = jumpDistance / Math.Max(0.5, (double)journeyDuration);
            long leadTicks = Math.Min(30L, Math.Max(10L, transitTotalTicks / 4));
            if (transitElapsedTicks >= (transitTotalTicks - leadTicks) && !triggeredArrivalLeadFX)
            {
                triggeredArrivalLeadFX = true;
                var iGrid = mainGrid as IMyCubeGrid;
                float gridWidth = iGrid != null && iGrid.LocalAABB.Width > iGrid.LocalAABB.Height ? iGrid.LocalAABB.Width : (iGrid != null ? iGrid.LocalAABB.Height : 10f);
                float scale = (mainGrid.GridSizeEnum == MyCubeSize.Large)
                    ? MathHelper.Clamp(gridWidth / 15f, 1.5f, 5.0f)
                    : MathHelper.Clamp(gridWidth / 8f, 0.8f, 2.5f);

                if (MyAPIGateway.Multiplayer.IsServer && !MyAPIGateway.Utilities.IsDedicated)
                {
                    SpawnGlobalArrivalLeadFX(JumpDestination, JumpDirection, scale, (float)avgTransitSpeedMps);
                }

                if (MyAPIGateway.Multiplayer.IsServer || MyAPIGateway.Utilities.IsDedicated)
                {
                    var fxMsg = new HyperspaceFXMessage
                    {
                        Position = JumpDestination != Vector3D.Zero ? JumpDestination : mainGrid.WorldMatrix.Translation,
                        Direction = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : mainGrid.WorldMatrix.Forward,
                        scale = scale,
                        speed = (float)avgTransitSpeedMps,
                        isArrival = true,
                        isArrivalLead = true
                    };
                    byte[] fxData = MyAPIGateway.Utilities.SerializeToBinary(fxMsg);
                    MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.hyperspaceFXPacket, fxData);
                }
            }

            if (transitElapsedTicks >= transitTotalTicks)
            {
                ExitHyperspace();
                return;
            }
        }

        private void UpdateTransitClientFX(Vector3D currentPos, float shakeMagnitude, bool playTransitLoop)
        {
            if (MyAPIGateway.Utilities.IsDedicated)
                return;

            bool isLocalPlayerOnboard = HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit);

            if (isLocalPlayerOnboard)
            {
                HyperspaceSunManager.instance.RequestSuppression(this, true);

                Vector3D soundAnchor = (MyAPIGateway.Session?.Camera != null)
                    ? MyAPIGateway.Session.Camera.Position
                    : currentPos;

                sound?.SetPosition(soundAnchor);

                if (playTransitLoop)
                {
                    if (transitElapsedTicks == 1)
                    {
                        InitTransitSound();
                        if (transitSound != null)
                        {
                            transitSound.SetPosition(soundAnchor);
                            transitSound.SetVelocity(Vector3.Zero);
                            transitSound.CanPlayLoopSounds = true;
                            transitSound.PlaySound(WarpSound.InHyperspace, true);
                            transitSound.VolumeMultiplier = 1f;
                        }
                    }
                    else if (transitElapsedTicks > 1 && transitSound != null)
                    {
                        transitSound.SetPosition(soundAnchor);
                        transitSound.SetVelocity(Vector3.Zero);

                        if (!transitSound.IsPlaying)
                        {
                            transitSound.PlaySound(WarpSound.InHyperspace, true);
                        }
                    }
                }

                UpdateTunnelParticle();

                var activeCockpit = gridSystem?.LocalSeat() as MyCockpit;
                if (activeCockpit != null)
                {
                    activeCockpit.AddShake(hyperdiction == null ? ShakeShaper.Natural(shakeMagnitude, 0.3f) : shakeMagnitude);
                }
            }
            else
            {
                HyperspaceSunManager.instance.ReleaseSuppression(this, true);

                if (transitSound != null && transitSound.IsPlaying)
                {
                    transitSound.StopSound(true);
                }
                if (hyperdictionSound != null && hyperdictionSound.IsPlaying)
                {
                    hyperdictionSound.StopSound(true);
                }
                StopTunnelParticle();
            }
        }

        private void PerformTransitObstacleCheck()
        {
            ResolveJumpObstacles();
        }

        private void ResolveJumpObstacles()
        {
            long gridId = gridSystem?.mainGrid != null ? gridSystem.mainGrid.EntityId : 0L;
            FleetJumpLobby lobby = (fleetLeaderGridId != 0L) ? FleetJumpSystem.GetLobbyByLeader(fleetLeaderGridId) : null;

            if (lobby != null && lobby.leaderGridId != gridId)
            {
                if (lobby.leaderJumpDistance > 1.0)
                {
                    jumpDistance = lobby.leaderJumpDistance;
                    JumpDestination = JumpOrigin + (JumpDirection * jumpDistance);
                }
                return;
            }

            Vector3D safeDest;
            double safeDist;
            if (TryAdjustDestinationForObstacles(gridSystem, fleetLeaderOrLobby, JumpOrigin, JumpDirection, jumpDistance, out safeDest, out safeDist, lobby != null ? lobby.formationRadius : 0.0))
            {
                JumpDestination = safeDest;
                jumpDistance = safeDist;
            }

            if (lobby != null)
                lobby.leaderJumpDistance = jumpDistance;
        }

        public void ExitHyperspace()
        {
            if (!canTransition) return;

            hostDrive?.warpSystem?.WatchOccupants(false);
            emergencyDropped = false;
            hostDrive?.warpSystem?.GyroNerfer(false);
            hyperdiction = null;
            HyperspaceSunManager.instance.ReleaseSuppression(this, false);
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            BoundingBoxD destBox = new BoundingBoxD(JumpDestination - new Vector3D(100000), JumpDestination + new Vector3D(100000));
            var arrPlanet = MyGamePruningStructure.GetClosestPlanet(ref destBox);
            if (arrPlanet != null)
            {
                Vector3D pCenter = arrPlanet.PositionComp.GetPosition();
                Vector3D testDest = JumpDestination;
                Vector3D pSurf = arrPlanet.GetClosestSurfacePointGlobal(ref testDest);
                double shipRadius = mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax();
                double minSafeAlt = 500.0 + shipRadius;
                double curAlt = (JumpDestination - pCenter).Length() - (pSurf - pCenter).Length();
                if (curAlt < minSafeAlt)
                {
                    Vector3D gNorm = Vector3D.Normalize(pSurf - pCenter);
                    JumpDestination = pSurf + (gNorm * minSafeAlt);
                }
            }

            MatrixD finalMatrix = JumpOrientation;
            finalMatrix.Translation = JumpDestination;

            if (MyAPIGateway.Multiplayer.IsServer || MyAPIGateway.Utilities.IsDedicated)
                mainGrid.Teleport(finalMatrix);

            if (mainGrid.Physics != null)
                mainGrid.Physics.ClearSpeed();

            StopTunnelParticle();
            StopArrivalTrailParticle();
            StopSound();
            triggeredArrivalLeadFX = false;
            double avgSpeedExitMps = jumpDistance / Math.Max(0.5, (double)journeyDuration);

            if (MyAPIGateway.Multiplayer.IsServer && !MyAPIGateway.Utilities.IsDedicated)
            {
                SpawnJumpArrivalFX();
                PlayJumpSound(WarpSound.CruiseEndSound, true);
            }

            if (MyAPIGateway.Multiplayer.IsServer || MyAPIGateway.Utilities.IsDedicated)
            {
                var iGrid = mainGrid as IMyCubeGrid;
                float gridWidth = iGrid != null && iGrid.LocalAABB.Width > iGrid.LocalAABB.Height ? iGrid.LocalAABB.Width : (iGrid != null ? iGrid.LocalAABB.Height : 10f);
                float scale = (mainGrid.GridSizeEnum == MyCubeSize.Large)
                    ? MathHelper.Clamp(gridWidth / 15f, 1.5f, 5.0f)
                    : MathHelper.Clamp(gridWidth / 8f, 0.8f, 2.5f);

                var fxMsg = new HyperspaceFXMessage
                {
                    Position = JumpDestination != Vector3D.Zero ? JumpDestination : mainGrid.WorldMatrix.Translation,
                    Direction = JumpDirection.LengthSquared() > 0.001 ? JumpDirection : mainGrid.WorldMatrix.Forward,
                    scale = scale,
                    speed = (float)avgSpeedExitMps,
                    isArrival = true,
                    isArrivalLead = false
                };
                byte[] fxData = MyAPIGateway.Utilities.SerializeToBinary(fxMsg);
                MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.hyperspaceFXPacket, fxData);
            }

            core.LeaveJumpSignature();
            core.AddJumpHeat(jumpDistance, true);
            PlayersInTransit.Clear();

            UnregisterClaim(mainGrid.EntityId);
            FleetJumpSystem.UnregisterFleetGrid(mainGrid.EntityId);
            fleetSynchronizedJourneyDuration = 0f;
            fleetLeaderGridId = 0L;
            isFleetHolding = false;
            fleetStaggerTicks = 0;
            chargeElapsedTicks = 0;
            holdElapsedTicks = 0;
            countdownElapsedTicks = 0;
            transitElapsedTicks = 0;
            core.ResetWatch();
            triggeredArrivalLeadFX = false;
            checkedObstacle25 = false;
            checkedObstacle50 = false;
            checkedObstacle90 = false;

            SelectedGpsCoords = null;
            selectedGpsName = string.Empty;
            state = HyperState.idle;
            SendMessage("ARRIVED AT TARGET", 5f, "White");
        }

        private void SpawnChargeParticle(string particleName)
        {
            if (MyAPIGateway.Utilities.IsDedicated || gridSystem?.mainGrid == null) return;
            var mainGrid = gridSystem.mainGrid;
            MatrixD gridMatrix = gridSystem.FindWorldMatrix(cockpit);
            Vector3D forward = gridMatrix.Forward;
            Vector3D origin = mainGrid.PositionComp.WorldAABB.Center;
            Vector3D effectOffset = forward * mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax() * 2.0;

            MatrixD fromDir = MatrixD.CreateWorld(origin + effectOffset, -forward, gridMatrix.Up);

            var iGrid = mainGrid as IMyCubeGrid;
            float gridWidth = iGrid.LocalAABB.Width > iGrid.LocalAABB.Height ? iGrid.LocalAABB.Width : iGrid.LocalAABB.Height;
            float scale = (mainGrid.GridSizeEnum == MyCubeSize.Large) ? (gridWidth / 60f) : (gridWidth / 30f);
            baseChargeScale = scale;

            MyParticlesManager.TryCreateParticleEffect(particleName, ref fromDir, ref origin, uint.MaxValue, out chargeParticle);
            if (chargeParticle != null)
                chargeParticle.UserScale = scale;
        }

        private void StartCountdownParticles()
        {
            StopChargeParticles();
            SpawnChargeParticle("WarpStart");
        }

        private void UpdateChargeParticles()
        {
            if (chargeParticle == null || chargeParticle.IsStopped || gridSystem?.mainGrid == null) return;
            var mainGrid = gridSystem.mainGrid;
            MatrixD gridMatrix = gridSystem.FindWorldMatrix(cockpit);
            Vector3D forward = gridMatrix.Forward;
            Vector3D effectOffset = forward * mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax() * 2.0;
            Vector3D origin = mainGrid.PositionComp.WorldAABB.Center + effectOffset;
            chargeParticle.SetTranslation(ref origin);

            float progress = (countdownElapsedTicks <= 150)
                ? 1.0f
                : MathHelper.Clamp((float)(countdownTotalTicks - countdownElapsedTicks) / 150f, 0f, 1f);

            chargeParticle.UserScale = baseChargeScale * progress;
        }

        private void StopChargeParticles()
        {
            if (chargeParticle == null) return;
            try
            {
                chargeParticle.StopEmitting(0.1f);
                chargeParticle.Stop(false);
            }
            catch { }
            chargeParticle = null;
            baseChargeScale = 1.0f;
        }

        private void StartTunnelParticle()
        {
            if (MyAPIGateway.Utilities.IsDedicated || gridSystem?.mainGrid == null) return;
            StopTunnelParticle();

            if (!HyperspaceSystem.IsLocalPlayerOnboard(gridSystem, PlayersInTransit)) return;

            UpdateTunnelParticle();
        }

        private void UpdateTunnelParticle()
        {
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null) return;

            Vector3D tunnelUp = (hyperdiction != null && JumpOrientation != default(MatrixD)) ? (Vector3D)JumpOrientation.Up : (Vector3D)mainGrid.WorldMatrix.Up;
            MatrixD matrix = TunnelMatrix(mainGrid, JumpDirection, tunnelUp);

            if (tunnelParticle == null)
                tunnelParticle = SpawnTunnelParticle(mainGrid, matrix);
            else
                tunnelParticle.WorldMatrix = matrix;
        }

        private void StopTunnelParticle()
        {
            if (tunnelParticle != null)
            {
                tunnelParticle.Stop(false);
                tunnelParticle = null;
            }
        }

        public static HyperTunnel SpawnTunnelParticle(MyCubeGrid grid, MatrixD matrix)
        {
            Vector3D halfExtents = ((IMyCubeGrid)grid).LocalAABB.HalfExtents;
            double radius = Math.Max(1.0, halfExtents.AbsMax());
            string size = radius < 14 ? "S" : radius < 42 ? "M" : radius < 118 ? "L" : "XL";
            double sizeRadius = radius < 14 ? 8 : radius < 42 ? 25 : radius < 118 ? 70 : 200;

            Vector3D localDir = Vector3D.TransformNormal(matrix.Backward, MatrixD.Transpose(grid.WorldMatrix));
            double halfLength = Math.Abs(localDir.X) * halfExtents.X + Math.Abs(localDir.Y) * halfExtents.Y + Math.Abs(localDir.Z) * halfExtents.Z;
            double distance = halfLength + 1.2 * Math.Max(6.0 * radius, 145.0);

            var tunnel = new HyperTunnel(distance);
            tunnel.front = CreateTunnelEffect("FSD_ProtoTunnel_" + size, tunnel.FrontMatrix(matrix));
            tunnel.rear = CreateTunnelEffect("FSD_ProtoTunnelRear_" + size, tunnel.RearMatrix(matrix));
            float scale = MathHelper.Clamp((float)(radius / sizeRadius), 0.6f, 2.5f);
            if (tunnel.front != null) tunnel.front.UserScale = scale;
            if (tunnel.rear != null) tunnel.rear.UserScale = scale;
            return tunnel.front == null && tunnel.rear == null ? null : tunnel;
        }

        private static MyParticleEffect CreateTunnelEffect(string name, MatrixD matrix)
        {
            MyParticleEffect effect;
            Vector3D position = matrix.Translation;
            if (!MyParticlesManager.TryCreateParticleEffect(name, ref matrix, ref position, uint.MaxValue, out effect))
                return null;
            return effect;
        }

        public class HyperTunnel
        {
            public MyParticleEffect front;
            public MyParticleEffect rear;
            private readonly double distance;

            public HyperTunnel(double distance)
            {
                this.distance = distance;
            }

            public MatrixD FrontMatrix(MatrixD center)
            {
                MatrixD m = center;
                m.Translation = center.Translation + center.Backward * distance;
                return m;
            }

            public MatrixD RearMatrix(MatrixD center)
            {
                return MatrixD.CreateWorld(center.Translation - center.Backward * distance, center.Backward, center.Up);
            }

            public MatrixD WorldMatrix
            {
                set
                {
                    if (front != null) front.WorldMatrix = FrontMatrix(value);
                    if (rear != null) rear.WorldMatrix = RearMatrix(value);
                }
            }

            public void StopEmitting(float seconds)
            {
                front?.StopEmitting(seconds);
                rear?.StopEmitting(seconds);
            }

            public void Stop(bool instant)
            {
                front?.Stop(instant);
                rear?.Stop(instant);
            }
        }

        public static MatrixD TunnelMatrix(MyCubeGrid grid, Vector3D direction, Vector3D up)
        {
            Vector3D forward = direction.LengthSquared() > 0.001 ? Vector3D.Normalize(direction) : grid.WorldMatrix.Forward;
            if (Math.Abs(Vector3D.Dot(forward, Vector3D.Normalize(up))) > 0.99)
                up = Vector3D.CalculatePerpendicularVector(forward);
            return MatrixD.CreateWorld(grid.PositionComp.WorldAABB.Center, -forward, up);
        }
        
        private void StopArrivalTrailParticle()
        {
            if (arrivalTrailParticle != null)
            {
                try
                {
                    arrivalTrailParticle.StopEmitting(0.05f);
                    arrivalTrailParticle.Stop(false);
                }
                catch { }
                arrivalTrailParticle = null;
            }
        }

        private void SpawnJumpOriginFX(float scale, float speedMps = 0f)
        {
            if (MyAPIGateway.Utilities.IsDedicated || gridSystem?.mainGrid == null) return;
            try
            {
                var mainGrid = gridSystem.mainGrid;
                Vector3D direction = JumpDirection;
                if (direction.LengthSquared() < 0.001)
                    direction = mainGrid.WorldMatrix.Forward;

                Vector3D origin = JumpOrigin;
                if (origin == Vector3D.Zero)
                    origin = mainGrid.WorldMatrix.Translation;

                SpawnGlobalOriginFX(origin, direction, scale, speedMps);
            }
            catch (Exception ex)
            {
                MyLog.Default.Error("[Hyperspace] SpawnJumpOriginFX error: " + ex);
            }
        }

        private void SpawnJumpArrivalFX(Vector3D? positionOverride = null)
        {
            if (MyAPIGateway.Utilities.IsDedicated || gridSystem?.mainGrid == null) return;

            try
            {
                var mainGrid = gridSystem.mainGrid;
                var iGrid = mainGrid as IMyCubeGrid;
                Vector3D direction = JumpDirection;
                if (direction.LengthSquared() < 0.001)
                    direction = mainGrid.WorldMatrix.Forward;

                Vector3D destination = JumpDestination;
                if (positionOverride.HasValue)
                    destination = positionOverride.Value;
                else if (destination == Vector3D.Zero)
                    destination = mainGrid.WorldMatrix.Translation;

                float forwardOffset = (float)(iGrid.LocalAABB.HalfExtents.Z + 8f);
                Vector3D fxPos = destination + direction * forwardOffset;

                float gridWidth = iGrid.LocalAABB.Width > iGrid.LocalAABB.Height ? iGrid.LocalAABB.Width : iGrid.LocalAABB.Height;
                float scale = (mainGrid.GridSizeEnum == MyCubeSize.Large)
                    ? MathHelper.Clamp(gridWidth / 15f, 1.5f, 5.0f)
                    : MathHelper.Clamp(gridWidth / 8f, 0.8f, 2.5f);

                SpawnGlobalArrivalFX(fxPos, direction, scale);
            }
            catch (Exception ex)
            {
                MyLog.Default.Error("[Hyperspace] SpawnJumpArrivalFX error: " + ex);
            }
        }

        private static void SpawnScaledJumpParticle(string effect, string fallback, Vector3D position, Vector3D direction, float scale, float speedMps)
        {
            if (direction.LengthSquared() < 0.001) direction = Vector3D.Forward;
            MatrixD worldMatrix = MatrixD.CreateWorld(position, direction, Vector3D.Up);
            MyParticleEffect particle;
            if (!MyParticlesManager.TryCreateParticleEffect(effect, ref worldMatrix, ref position, uint.MaxValue, out particle))
            {
                MyParticlesManager.TryCreateParticleEffect(fallback, ref worldMatrix, ref position, uint.MaxValue, out particle);
            }
            if (particle != null)
            {
                float speedFactor = speedMps > 0f ? MathHelper.Clamp(speedMps / 50000f, 0.8f, 3.0f) : 1f;
                particle.UserScale = (scale > 0 ? scale : 2.5f) * (float)Math.Pow(speedFactor, 0.25);
            }
        }

        public static void SpawnGlobalOriginFX(Vector3D origin, Vector3D direction, float scale, float speedMps)
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;
            try
            {
                SpawnScaledJumpParticle("HyperspaceJumpOrigin", "BlinkDriveTrail", origin, direction, scale, speedMps);

                var emitter = new MyEntity3DSoundEmitter(null);
                emitter.SetPosition(origin);
                emitter.VolumeMultiplier = CalculateSpatialFleetVolumeScale(origin, RecentOriginEvents);
                emitter.PlaySound(WarpSound.HyperspaceJump, true);
            }
            catch (Exception ex)
            {
                MyLog.Default.Error("[Hyperspace] SpawnGlobalOriginFX error: " + ex);
            }
        }

        public static void SpawnGlobalArrivalLeadFX(Vector3D destination, Vector3D direction, float scale, float speedMps)
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;
            try
            {
                SpawnScaledJumpParticle("HyperspaceJumpArrivalLead", "HyperspaceJumpArrival", destination, direction, scale, speedMps);
            }
            catch (Exception ex)
            {
                MyLog.Default.Error("[Hyperspace] SpawnGlobalArrivalLeadFX error: " + ex);
            }
        }

        public static void SpawnGlobalArrivalFX(Vector3D destination, Vector3D direction, float scale)
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;
            try
            {
                if (direction.LengthSquared() < 0.001) direction = Vector3D.Forward;
                Vector3D fxPos = destination + direction * 10f;
                MatrixD worldMatrix = MatrixD.CreateWorld(fxPos, direction, Vector3D.Up);
                MyParticleEffect arrivalParticle;
                if (!MyParticlesManager.TryCreateParticleEffect("HyperspaceJumpArrival", ref worldMatrix, ref fxPos, uint.MaxValue, out arrivalParticle))
                {
                    MyParticlesManager.TryCreateParticleEffect("HyperspaceJumpOrigin", ref worldMatrix, ref fxPos, uint.MaxValue, out arrivalParticle);
                }
                if (arrivalParticle != null)
                    arrivalParticle.UserScale = scale > 0 ? scale : 2.5f;

                var emitter = new MyEntity3DSoundEmitter(null);
                emitter.SetPosition(destination);
                emitter.VolumeMultiplier = CalculateSpatialFleetVolumeScale(destination, RecentArrivalEvents);
                emitter.PlaySound(WarpSound.CruiseEndSound, true);
            }
            catch (Exception ex)
            {
                MyLog.Default.Error("[Hyperspace] SpawnGlobalArrivalFX error: " + ex);
            }
        }
    }

    public class HyperspaceSunManager
    {
        private static HyperspaceSunManager createdInstance;
        public static HyperspaceSunManager instance => createdInstance ?? (createdInstance = new HyperspaceSunManager());

        private readonly List<object> ActiveSources = new List<object>();

        private const float suppressedIntensity = 0.0001f;
        private const float fadeInSeconds = 1f;
        private const float skyFogDensity = 0.003f;

        private bool isSuppressed = false;
        private bool isSpectatorActive = false;
        private bool fading;
        private float fadeTime;


        public void Init(string modPath)
        {
        }

        public void RequestSuppression(object source, bool isLocalPlayerOnboard)
        {
            if (MyAPIGateway.Utilities.IsDedicated || source == null || !isLocalPlayerOnboard)
                return;

            if (!ActiveSources.Contains(source))
                ActiveSources.Add(source);

            if (!isSuppressed)
            {
                isSuppressed = true;
                isSpectatorActive = false;
                fading = false;
                UpdateLighting();
            }
        }

        public void ReleaseSuppression(object source, bool instant)
        {
            if (MyAPIGateway.Utilities.IsDedicated || source == null)
                return;

            ActiveSources.Remove(source);

            if (ActiveSources.Count == 0 && isSuppressed)
            {
                DeactivateSuppression(instant);
            }
        }

        private void DeactivateSuppression(bool instant)
        {
            isSuppressed = false;

            var weather = MyAPIGateway.Session?.WeatherEffects;
            ClearSkyFog();
            if (weather != null && weather.SunIntensityOverride.HasValue)
            {
                if (instant)
                {
                    weather.SunIntensityOverride = null;
                }
                else
                {
                    fading = true;
                    fadeTime = 0f;
                }
            }
        }

        public void UpdateSimulation()
        {
            if (MyAPIGateway.Utilities.IsDedicated)
                return;

            if (!isSuppressed)
            {
                UpdateFade();
                return;
            }

            UpdateLighting();
        }

        private static void SetSkyFog()
        {
            var weather = MyAPIGateway.Session?.WeatherEffects;
            if (weather == null || weather.FogSkyboxOverride.HasValue && weather.FogSkyboxOverride.Value == 1f)
                return;
            weather.FogColorOverride = Vector3.Zero;
            weather.FogDensityOverride = skyFogDensity;
            weather.FogMultiplierOverride = 1f;
            weather.FogSkyboxOverride = 1f;
        }

        private static void ClearSkyFog()
        {
            var weather = MyAPIGateway.Session?.WeatherEffects;
            if (weather == null)
                return;
            weather.FogColorOverride = null;
            weather.FogDensityOverride = null;
            weather.FogMultiplierOverride = null;
            weather.FogSkyboxOverride = null;
        }

        private void UpdateFade()
        {
            if (!fading)
                return;

            var weather = MyAPIGateway.Session?.WeatherEffects;
            fadeTime += 1f / 60f;
            if (weather == null || fadeTime >= fadeInSeconds)
            {
                fading = false;
                if (weather != null)
                    weather.SunIntensityOverride = null;
                return;
            }

            float t = fadeTime / fadeInSeconds;
            weather.SunIntensityOverride = suppressedIntensity + 50f * t * t;
        }

        private void UpdateLighting()
        {
            var weather = MyAPIGateway.Session?.WeatherEffects;
            if (weather == null)
                return;

            bool isSpectator = !LocalView.isOnboardCamera;
            if (isSpectator)
            {
                if (!isSpectatorActive)
                {
                    isSpectatorActive = true;
                    if (weather.SunIntensityOverride.HasValue)
                        weather.SunIntensityOverride = null;
                    ClearSkyFog();
                }
                return;
            }

            isSpectatorActive = false;
            if (!weather.SunIntensityOverride.HasValue || weather.SunIntensityOverride.Value != suppressedIntensity)
                weather.SunIntensityOverride = suppressedIntensity;
            SetSkyFog();
        }

        public void Unload()
        {
            if (isSuppressed)
            {
                DeactivateSuppression(true);
            }

            if (fading && MyAPIGateway.Session?.WeatherEffects != null)
                MyAPIGateway.Session.WeatherEffects.SunIntensityOverride = null;
            ClearSkyFog();

            ActiveSources.Clear();
            createdInstance = null;
        }
    }

    public enum JumpText
    {
        gridInvalid,
        damaged,
        power,
        isStatic,
        gravity,
        proximity,
        noPilot,
        tooClose,
        tooFar,
        noCharge,
        planet,
        destGravity,
        clearance,
        waitDamaged,
        waitPower,
        waitGravity,
        chargeDamaged,
        chargePower,
        chargeGravity,
        runUpDamaged,
        runUpPower,
        runUpGravity,
        controlLost,
        seatLost,
        planetAbort,
        destGravityAbort,
        noChargeAtEntry,
        powerAtEntry,
        transitOffline,
        transitPower,
        transitGravity,
        transitTerrain,
        transitControl,
        pathGravity,
        pathGravityAbort
    }

    public enum JumpPhase
    {
        wait,
        charge,
        runUp
    }

    public interface IJumpDrive
    {
        WarpDrive hostDrive { get; }
        GridSystem gridSystem { get; }
        HyperspaceSystem.JumpMode mode { get; set; }
        Vector3D? SelectedGpsCoords { get; set; }
        string selectedGpsName { get; set; }
        long fleetLeaderGridId { get; set; }
        Vector3D JumpOrigin { get; }
        bool isFleetJump { get; }
        double clearanceMinReach { get; }
        double GetCurrentManualDistance();
        void SendMessage(string msg, float seconds, string font, long playerId);
    }

    public class HyperdriveSystem
    {
        public const string obstacleSafeZone = "Cannot Start FS Drive - SafeZone in flight path!";
        public const string obstacleGrid = "Cannot Start FS Drive - Obstacle ahead: {0}";
        public const string obstacleAsteroid = "Cannot Start FS Drive - Asteroid in flight path!";

        private readonly IJumpDrive drive;
        private IMyShipController pressedSeat;
        private long pilotSampleTick = long.MinValue;
        private bool pilotSample;
        private int fsdLossTicks;
        private int controlLossTicks;
        private int blackoutTicks;

        public Vector3D TargetOrigin { get; private set; }
        public Vector3D TargetDestination { get; private set; }
        public Vector3D TargetDirection { get; private set; }
        public double targetDistance { get; private set; }
        public bool targetClearance { get; private set; }

        public HyperdriveSystem(IJumpDrive drive)
        {
            this.drive = drive;
        }

        public string JumpMessage(JumpText text)
        {
            var warpSys = drive.hostDrive?.warpSystem;
            switch (text)
            {
                case JumpText.gridInvalid: return "GRID NOT INITIALIZED";
                case JumpText.damaged: return warpSys?.warnDamagedHUD;
                case JumpText.power: return warpSys?.warnPowerHUD;
                case JumpText.isStatic: return warpSys?.warnIsStaticHUD;
                case JumpText.gravity: return "CANNOT ENGAGE FS DRIVE IN NATURAL GRAVITY";
                case JumpText.proximity: return warpSys?.warnProximityHUD;
                case JumpText.noPilot: return "CANNOT JUMP - NO PILOT SEATED!";
                case JumpText.tooClose: return "Target below minimum jump range ({0:N0}km)!";
                case JumpText.tooFar: return "Target exceeds maximum range ({0:N0}km)!";
                case JumpText.noCharge: return "INSUFFICIENT CAPACITOR CHARGE! Need {0:N1} MWh, stored {1:N1} MWh";
                case JumpText.planet: return "Trajectory obstructed by {0}!";
                case JumpText.destGravity: return "Destination inside natural gravity!";
                case JumpText.pathGravity: return "Jump path crosses {0} gravity!";
                case JumpText.clearance: return "OBSTRUCTION AT ARRIVAL - 500m CLEARANCE APPLIED";
                case JumpText.waitDamaged:
                case JumpText.waitPower:
                case JumpText.waitGravity: return "CHARGE COLLAPSED - HAZARD DETECTED";
                case JumpText.chargeDamaged: return "FS DRIVE DAMAGED - CHARGING ABORTED";
                case JumpText.chargePower: return "POWER FAILURE - CHARGING ABORTED";
                case JumpText.chargeGravity: return "GRAVITY WELL DETECTED - CHARGING ABORTED";
                case JumpText.runUpDamaged:
                case JumpText.runUpPower:
                case JumpText.runUpGravity: return "JUMP ABORTED - HAZARD DETECTED";
                case JumpText.controlLost: return "JUMP ABORTED - CONTROL LOST";
                case JumpText.seatLost: return "COCKPIT LOST";
                case JumpText.planetAbort: return "TRAJECTORY OBSTRUCTED BY {1}!";
                case JumpText.destGravityAbort: return "DESTINATION INSIDE NATURAL GRAVITY!";
                case JumpText.pathGravityAbort: return "JUMP PATH CROSSES {1} GRAVITY!";
                case JumpText.noChargeAtEntry: return "INSUFFICIENT CAPACITOR CHARGE!";
                case JumpText.powerAtEntry: return "POWER FAILURE - JUMP ABORTED AT ENTRY";
                case JumpText.transitOffline: return "FS DRIVE OFFLINE - EMERGENCY DROP!";
                case JumpText.transitPower: return "POWER FAILURE - EMERGENCY DROP!";
                case JumpText.transitGravity: return "GRAVITY WELL EXCLUSION ZONE - EMERGENCY DROP!";
                case JumpText.transitTerrain: return "TERRAIN PROXIMITY - EMERGENCY DROP 500m FROM GROUND!";
                case JumpText.transitControl: return "CONTROL LOST - EMERGENCY DROP!";
                default: return null;
            }
        }

        public string Text(JumpText text, params object[] args)
        {
            string msg = JumpMessage(text);
            if (string.IsNullOrEmpty(msg) || args == null || args.Length == 0)
                return msg;
            return string.Format(msg, args);
        }

        private void Say(JumpText text, long playerId, params object[] args)
        {
            drive.SendMessage(Text(text, args), 5f, "Red", playerId);
        }

        internal class SignatureFleet
        {
            public float mass;
            public Vector3D massCenter;
            public double distance;
            public int ticks;
            public readonly HashSet<long> arrived = new HashSet<long>();
            public readonly HashSet<long> grids = new HashSet<long>();
        }

        internal struct SignatureMarker
        {
            public long identityId;
            public IMyGps gps;
            public double expires;
        }

        internal static readonly Dictionary<long, SignatureFleet> signatureFleets = new Dictionary<long, SignatureFleet>();
        internal static readonly List<SignatureMarker> signatureMarkers = new List<SignatureMarker>();
        internal static readonly List<IMyPlayer> signaturePlayers = new List<IMyPlayer>();
        internal static MyEntity3DSoundEmitter signatureEmitter;
        private static int signatureExpiryTicks;

        private static float jumpSignatureMinMass = 2000000f;
        private static float jumpSignatureMaxMass = 5000000f;
        private static float jumpSignatureMinJumpDistance = 50000f;
        private static float jumpSignatureMaxJumpDistance = 500000f;
        private static float jumpSignatureMinBroadcastRange = 25000f;
        private static float jumpSignatureMaxBroadcastRange = 500000f;
        private static bool jumpSignatureRequirePlayerInRange = true;
        private static Color jumpSignatureGPSColor = new Color(215, 60, 60);
        private static string jumpSignatureGPSAudioCue = "ArcHudGPSNotification3";
        private static int jumpSignatureGPSLifetime = 300;

        public static void LoadJumpSignatureSettings()
        {
            foreach (MyComponentDefinitionBase definition in MyDefinitionManager.Static.GetEntityComponentDefinitions())
            {
                if (definition.Id.SubtypeName != "FSDJumpSignature")
                    continue;

                string text = definition.DescriptionText;
                if (string.IsNullOrEmpty(text))
                    return;

                foreach (string entry in text.Split('['))
                {
                    int colon = entry.IndexOf(':');
                    int end = entry.IndexOf(']');
                    if (colon < 0 || end < colon)
                        continue;

                    string value = entry.Substring(colon + 1, end - colon - 1).Trim();
                    float number;
                    bool isNumber = float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number) && number >= 0f;
                    switch (entry.Substring(0, colon).Trim())
                    {
                        case "JumpSignatureMinMass": if (isNumber) jumpSignatureMinMass = number; break;
                        case "JumpSignatureMaxMass": if (isNumber) jumpSignatureMaxMass = number; break;
                        case "JumpSignatureMinJumpDistance": if (isNumber) jumpSignatureMinJumpDistance = number; break;
                        case "JumpSignatureMaxJumpDistance": if (isNumber) jumpSignatureMaxJumpDistance = number; break;
                        case "JumpSignatureMinBroadcastRange": if (isNumber) jumpSignatureMinBroadcastRange = number; break;
                        case "JumpSignatureMaxBroadcastRange": if (isNumber) jumpSignatureMaxBroadcastRange = number; break;
                        case "JumpSignatureRequirePlayerInRange":
                            bool flag;
                            if (bool.TryParse(value, out flag))
                                jumpSignatureRequirePlayerInRange = flag;
                            break;
                        case "JumpSignatureGPSAudioCue": jumpSignatureGPSAudioCue = value; break;
                        case "JumpSignatureGPSLifetime": if (isNumber && number >= 1f) jumpSignatureGPSLifetime = (int)number; break;
                        case "JumpSignatureGPSColor":
                            string[] rgb = value.Split(',');
                            int r, g, b;
                            if (rgb.Length == 3 && int.TryParse(rgb[0].Trim(), out r) && int.TryParse(rgb[1].Trim(), out g) && int.TryParse(rgb[2].Trim(), out b))
                                jumpSignatureGPSColor = new Color(Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));
                            break;
                    }
                }
                return;
            }
        }

        public void LeaveJumpSignature()
        {
            var mainGrid = drive.gridSystem?.mainGrid;
            if (!MyAPIGateway.Multiplayer.IsServer || mainGrid == null)
                return;

            long leader = drive.fleetLeaderGridId;
            SignatureFleet fleet;
            if (leader == 0L || !signatureFleets.TryGetValue(leader, out fleet))
            {
                fleet = new SignatureFleet();
                if (leader != 0L)
                    signatureFleets[leader] = fleet;
            }

            float mass = drive.hostDrive?.warpSystem?.GetShipMass() ?? 0f;
            fleet.massCenter = (fleet.massCenter * fleet.mass + mainGrid.PositionComp.WorldAABB.Center * mass) / Math.Max(fleet.mass + mass, 1f);
            fleet.mass += mass;
            fleet.distance = Math.Max(fleet.distance, Vector3D.Distance(drive.JumpOrigin, mainGrid.PositionComp.GetPosition()));
            fleet.arrived.Add(mainGrid.EntityId);
            foreach (IMyCubeGrid grid in drive.gridSystem.gridGroup)
                fleet.grids.Add(grid.EntityId);

            if (leader == 0L)
                GrantJumpSignature(fleet);
        }

        public static void UpdateJumpSignatures()
        {
            if (signatureFleets.Count > 0)
            {
                long done = 0L;
                foreach (var pair in signatureFleets)
                {
                    pair.Value.ticks++;
                    if (pair.Value.ticks > 3600 || !FleetJumpSystem.FleetInTransit(pair.Key, pair.Value.arrived))
                    {
                        done = pair.Key;
                        break;
                    }
                }

                if (done != 0L)
                {
                    GrantJumpSignature(signatureFleets[done]);
                    signatureFleets.Remove(done);
                }
            }

            if (signatureMarkers.Count == 0 || ++signatureExpiryTicks < 60)
                return;

            signatureExpiryTicks = 0;
            double now = MyAPIGateway.Session.ElapsedPlayTime.TotalSeconds;
            for (int i = signatureMarkers.Count - 1; i >= 0; i--)
            {
                if (signatureMarkers[i].expires > now)
                    continue;

                MyAPIGateway.Session.GPS.RemoveGps(signatureMarkers[i].identityId, signatureMarkers[i].gps);
                signatureMarkers.RemoveAt(i);
            }
        }

        private static float SignatureFactor(float value, float min, float max)
        {
            if (!(max > min))
                return value < max ? 0f : 1f;
            return MathHelper.Clamp((value - min) / (max - min), 0f, 1f);
        }

        private static void GrantJumpSignature(SignatureFleet fleet)
        {
            if (!MyAPIGateway.Session.SessionSettings.EnableJumpSignatures)
                return;

            float strength = SignatureFactor(fleet.mass, jumpSignatureMinMass, jumpSignatureMaxMass)
                * SignatureFactor((float)fleet.distance, jumpSignatureMinJumpDistance, jumpSignatureMaxJumpDistance);
            if (!(strength > 0f))
                return;

            float range = MathHelper.Lerp(jumpSignatureMinBroadcastRange, jumpSignatureMaxBroadcastRange, strength);
            string name = VRage.MyTexts.GetString(MyStringId.GetOrCompute("Gps_JumpSignatureName"));
            string description = VRage.MyTexts.GetString(MyStringId.GetOrCompute("Gps_JumpSignatureDescription"));
            double expires = MyAPIGateway.Session.ElapsedPlayTime.TotalSeconds + jumpSignatureGPSLifetime;
            long localId = MyAPIGateway.Session.Player?.IdentityId ?? 0L;

            signaturePlayers.Clear();
            MyAPIGateway.Players.GetPlayers(signaturePlayers);
            foreach (IMyPlayer player in signaturePlayers)
            {
                if (player.IsBot || player.Character == null)
                    continue;

                IMyEntity top = player.Character.GetTopMostParent();
                if (top != null && fleet.grids.Contains(top.EntityId))
                    continue;

                if (jumpSignatureRequirePlayerInRange && Vector3D.DistanceSquared(player.Character.GetPosition(), fleet.massCenter) > (double)range * range)
                    continue;

                IMyGps gps = MyAPIGateway.Session.GPS.Create(name, description, fleet.massCenter, true, false);
                gps.GPSColor = jumpSignatureGPSColor;
                MyAPIGateway.Session.GPS.AddGps(player.IdentityId, gps);
                signatureMarkers.Add(new SignatureMarker { identityId = player.IdentityId, gps = gps, expires = expires });

                if (player.IdentityId == localId)
                    JumpSignatureDetected();
                else
                    MyAPIGateway.Multiplayer.SendMessageTo(WarpDriveSession.jumpSignaturePacket, new byte[1], player.SteamUserId);
            }
            signaturePlayers.Clear();
        }

        public static void JumpSignatureDetected()
        {
            if (MyAPIGateway.Utilities.IsDedicated)
                return;

            MyAPIGateway.Utilities.ShowNotification(VRage.MyTexts.GetString(MyStringId.GetOrCompute("Notification_JumpSignatureDetected")), 5000, "Red");

            if (string.IsNullOrEmpty(jumpSignatureGPSAudioCue))
                return;

            if (signatureEmitter == null)
                signatureEmitter = new MyEntity3DSoundEmitter(null) { CanPlayLoopSounds = false };

            var camera = MyAPIGateway.Session?.Camera;
            if (camera != null)
                signatureEmitter.SetPosition(camera.Position);

            signatureEmitter.PlaySound(new MySoundPair(jumpSignatureGPSAudioCue, true), true, force2D: true, alwaysHearOnRealistic: true);
        }

        public void PressSeat(long playerId)
        {
            pressedSeat = HyperspaceSystem.SeatOf(drive.gridSystem, playerId);
        }

        public IMyShipController controlSeat
        {
            get
            {
                var seat = pressedSeat;
                var gridSystem = drive.gridSystem;
                if (seat == null || seat.Closed || !seat.IsFunctional || gridSystem == null || !gridSystem.Contains((MyCubeGrid)seat.CubeGrid))
                    return null;
                return seat;
            }
        }

        public long fleetLeaderOrLobby
        {
            get { return drive.fleetLeaderGridId != 0L ? drive.fleetLeaderGridId : FleetJumpSystem.GetLeaderIdForGrid(drive.gridSystem?.mainGrid?.EntityId ?? 0L); }
        }

        public bool isUnmannedFleetMember
        {
            get
            {
                var mainGrid = drive.gridSystem?.mainGrid;
                if (mainGrid == null || controlSeat != null)
                    return false;
                long leader = fleetLeaderOrLobby;
                return leader != 0L && leader != mainGrid.EntityId;
            }
        }

        public IMyShipController cockpit
        {
            get
            {
                var seat = controlSeat;
                if (seat != null || !isUnmannedFleetMember)
                    return seat;

                return FleetJumpSystem.AnyShipController(drive.gridSystem);
            }
        }

        public bool HasSeatedPilot()
        {
            var seat = controlSeat;
            if (seat != null)
                return seat.Pilot != null;
            return isUnmannedFleetMember;
        }

        public bool HasSeatedPilotSampled()
        {
            long now = WarpDriveSession.instance != null ? WarpDriveSession.instance.runtime : 0L;
            long id = drive.gridSystem?.mainGrid != null ? drive.gridSystem.mainGrid.EntityId : 0L;
            long ttl = 8 + (id & 0x7FFFFFFF) % 5;

            if (pilotSampleTick != long.MinValue && now >= pilotSampleTick && now - pilotSampleTick < ttl)
                return pilotSample;

            pilotSample = HasSeatedPilot();
            pilotSampleTick = now;
            return pilotSample;
        }

        public bool HasHumanPilot()
        {
            return controlSeat?.Pilot != null;
        }

        public bool IsProximityDanger(MatrixD gridMatrix, MyCubeGrid warpGrid)
        {
            var gridSystem = drive.gridSystem;
            if (warpGrid == null || warpGrid.Physics == null || gridSystem == null)
                return false;

            IMyEntity obstacle = WarpDrive.ProximityDanger(gridMatrix, gridSystem, 0, true, fleetLeaderOrLobby);
            if (obstacle == null)
                return false;

            var foundGrid = obstacle as IMyCubeGrid;
            if (obstacle is MySafeZone)
                drive.SendMessage(obstacleSafeZone, 4f, "Red", 0L);
            else if (foundGrid != null)
            {
                string gridName = !string.IsNullOrWhiteSpace(foundGrid.DisplayName) ? foundGrid.DisplayName :
                                  (!string.IsNullOrWhiteSpace(foundGrid.CustomName) ? foundGrid.CustomName : "Ship/Station");
                drive.SendMessage(string.Format(obstacleGrid, gridName), 4f, "Red", 0L);
            }
            else if (obstacle is MyVoxelBase)
                drive.SendMessage(obstacleAsteroid, 4f, "Red", 0L);

            return true;
        }

        private bool OtherModeRunning()
        {
            var warpSys = drive.hostDrive?.warpSystem;
            if (warpSys == null)
                return false;

            if (warpSys.warpState != WarpSystem.State.idle)
                return true;
            if (warpSys.hyperspace != null && warpSys.hyperspace != drive && warpSys.hyperspace.state != HyperspaceSystem.HyperState.idle)
                return true;
            if (warpSys.capitalFSD != null && warpSys.capitalFSD != drive && warpSys.capitalFSD.state != CapitalFSD.CapState.idle)
                return true;
            return false;
        }

        public bool CanInitiateJump(long playerId)
        {
            if (PassesPressChecks(playerId))
                return true;

            Fizzle(playerId);
            return false;
        }

        public void Fizzle(long playerId)
        {
            if (NetAuthority.isAuthority)
                drive.hostDrive?.warpSystem?.PlaySpoolStop(drive.hostDrive, playerId);
        }

        public void Restabilize()
        {
            drive.hostDrive?.IsRestabilizing();
        }

        public void AddJumpHeat(double jumpDistance, bool completed)
        {
            var hostDrive = drive.hostDrive;
            var mainGrid = drive.gridSystem?.mainGrid;
            if (hostDrive?.warpSystem == null || mainGrid == null)
                return;

            hostDrive.warpSystem.AddJumpHeat(hostDrive, completed ? jumpDistance : Math.Min(jumpDistance, Vector3D.Distance(drive.JumpOrigin, mainGrid.PositionComp.GetPosition())));
        }

        private bool PassesPressChecks(long playerId)
        {
            var gridSystem = drive.gridSystem;
            var hostDrive = drive.hostDrive;
            var warpSys = hostDrive?.warpSystem;
            var mainGrid = gridSystem?.mainGrid;
            if (hostDrive?.block == null || warpSys == null || mainGrid == null)
            {
                Say(JumpText.gridInvalid, playerId);
                return false;
            }

            PressSeat(playerId);

            string hyperdictionBlock = HyperdictionRules.JumpBlocker(mainGrid, true);
            if (hyperdictionBlock != null)
            {
                drive.SendMessage(hyperdictionBlock, 4f, "Red", playerId);
                return false;
            }

            if (OtherModeRunning())
                return false;

            if (hostDrive.isRestabilizing && hostDrive.warpSystem != null)
            {
                drive.SendMessage(hostDrive.warpSystem.warnRestabilizingHUD, 2f, "White", playerId);
                return false;
            }
            
            if (!hostDrive.block.IsFunctional || !hostDrive.block.IsWorking)
            {
                Say(JumpText.damaged, playerId);
                return false;
            }

            if (!hostDrive.hasPower)
            {
                Say(JumpText.power, playerId);
                return false;
            }

            if (gridSystem.isStatic || warpSys.ConnectedStatic(mainGrid))
            {
                Say(JumpText.isStatic, playerId);
                return false;
            }

            if (HyperspaceSystem.InNaturalGravity(mainGrid.PositionComp.GetPosition()))
            {
                Say(JumpText.gravity, playerId);
                return false;
            }

            string heatBlock = warpSys.HeatBlocker(hostDrive);
            if (heatBlock != null)
            {
                drive.SendMessage(heatBlock, 5f, "Red", playerId);
                return false;
            }

            var seat = cockpit;
            if (IsProximityDanger(gridSystem.FindWorldMatrix(seat), mainGrid))
            {
                Say(JumpText.proximity, playerId);
                return false;
            }

            if (seat == null || !HasSeatedPilot())
            {
                Say(JumpText.noPilot, playerId);
                return false;
            }

            return ResolveTarget(seat, playerId);
        }

        private bool ResolveTarget(IMyShipController seat, long playerId)
        {
            var gridSystem = drive.gridSystem;
            var hostDrive = drive.hostDrive;

            if (!drive.SelectedGpsCoords.HasValue || string.IsNullOrEmpty(drive.selectedGpsName))
            {
                var rc = seat as IMyRemoteControl;
                if (rc != null && !rc.CurrentWaypoint.IsEmpty() && rc.CurrentWaypoint.Coords != Vector3D.Zero)
                {
                    drive.mode = HyperspaceSystem.JumpMode.gpsWaypoint;
                    drive.SelectedGpsCoords = rc.CurrentWaypoint.Coords;
                    drive.selectedGpsName = rc.CurrentWaypoint.Name;
                }
                else
                {
                    drive.mode = HyperspaceSystem.JumpMode.manualDistance;
                }
            }

            TargetOrigin = gridSystem.mainGrid.PositionComp.GetPosition();
            if (drive.mode == HyperspaceSystem.JumpMode.gpsWaypoint && drive.SelectedGpsCoords.HasValue)
            {
                TargetDestination = drive.SelectedGpsCoords.Value;
                targetDistance = Vector3D.Distance(seat.WorldMatrix.Translation, TargetDestination);
                TargetDirection = Vector3D.Normalize(TargetDestination - TargetOrigin);
            }
            else
            {
                targetDistance = drive.GetCurrentManualDistance();
                TargetDirection = seat.WorldMatrix.Forward;
                TargetDestination = TargetOrigin + (TargetDirection * targetDistance);
            }

            Vector3D safeDest;
            double safeDist;
            targetClearance = HyperspaceSystem.TryAdjustDestinationForObstacles(gridSystem, fleetLeaderOrLobby, TargetOrigin, TargetDirection, targetDistance, out safeDest, out safeDist, 0.0, drive.clearanceMinReach);
            if (targetClearance)
            {
                TargetDestination = safeDest;
                targetDistance = safeDist;
            }

            if (targetDistance < HyperspaceSystem.minJumpDistance)
            {
                Say(JumpText.tooClose, playerId, HyperspaceSystem.minJumpDistance / 1000.0);
                return false;
            }

            if (targetDistance > hostDrive.MaxJumpRange())
            {
                Say(JumpText.tooFar, playerId, hostDrive.MaxJumpRange() / 1000.0);
                return false;
            }

            if (!hostDrive.HasEnergyForJump(targetDistance))
            {
                Say(JumpText.noCharge, playerId, hostDrive.JumpEnergyMWh(targetDistance), hostDrive.capStoredMWh);
                return false;
            }

            string blockedPlanet;
            if (HyperspaceSystem.IsTrajectoryBlockedByPlanet(TargetOrigin, TargetDestination, out blockedPlanet))
            {
                Say(JumpText.planet, playerId, blockedPlanet, blockedPlanet.ToUpper());
                return false;
            }

            if (HyperspaceSystem.InNaturalGravity(TargetDestination))
            {
                Say(JumpText.destGravity, playerId);
                return false;
            }

            if (HyperspaceSystem.IsTrajectoryInGravity(TargetOrigin, TargetDestination, out blockedPlanet))
            {
                Say(JumpText.pathGravity, playerId, blockedPlanet, blockedPlanet.ToUpper());
                return false;
            }

            return true;
        }

        public string Hazard(JumpPhase phase, long ticks)
        {
            var gridSystem = drive.gridSystem;
            var hostDrive = drive.hostDrive;
            var mainGrid = gridSystem?.mainGrid;
            if (mainGrid == null)
                return null;

            if (hostDrive?.block == null || !hostDrive.block.IsFunctional || !hostDrive.block.IsWorking)
                return Text(phase == JumpPhase.wait ? JumpText.waitDamaged : phase == JumpPhase.charge ? JumpText.chargeDamaged : JumpText.runUpDamaged);
            if (!hostDrive.hasPower || !hostDrive.hasJumpPower)
                return Text(phase == JumpPhase.wait ? JumpText.waitPower : phase == JumpPhase.charge ? JumpText.chargePower : JumpText.runUpPower);
            if (HyperspaceSystem.InNaturalGravity(mainGrid.PositionComp.GetPosition()))
                return Text(phase == JumpPhase.wait ? JumpText.waitGravity : phase == JumpPhase.charge ? JumpText.chargeGravity : JumpText.runUpGravity);
            if (!HasSeatedPilotSampled())
                return Text(JumpText.controlLost);
            if (gridSystem.isStatic || (hostDrive.warpSystem != null && hostDrive.warpSystem.ConnectedStatic(mainGrid)))
                return Text(JumpText.isStatic);

            bool fleet = drive.isFleetJump;
            var seat = cockpit;
            if (seat == null && !(phase == JumpPhase.charge && fleet))
                return Text(JumpText.seatLost);

            if (!fleet && ObstacleScanTick(ticks) && IsProximityDanger(gridSystem.FindWorldMatrix(seat), mainGrid))
                return Text(JumpText.proximity);

            return null;
        }

        public string PlanetAbort(Vector3D origin, Vector3D destination)
        {
            string blockedPlanet;
            if (HyperspaceSystem.IsTrajectoryBlockedByPlanet(origin, destination, out blockedPlanet))
                return Text(JumpText.planetAbort, blockedPlanet, blockedPlanet.ToUpper());
            if (HyperspaceSystem.InNaturalGravity(destination))
                return Text(JumpText.destGravityAbort);
            if (HyperspaceSystem.IsTrajectoryInGravity(origin, destination, out blockedPlanet))
                return Text(JumpText.pathGravityAbort, blockedPlanet, blockedPlanet.ToUpper());
            return null;
        }

        public string Enter(Vector3D origin, Vector3D destination, double distance)
        {
            string blocked = PlanetAbort(origin, destination);
            if (blocked != null)
                return blocked;

            var hostDrive = drive.hostDrive;
            if (hostDrive == null)
                return Text(JumpText.noChargeAtEntry);
            double energy = hostDrive.JumpEnergyMWh(distance);
            if (drive.isFleetJump && hostDrive.capStoredMWh < energy && hostDrive.HasEnergyForJump(distance - FleetJumpSystem.fleetRangeTolerance))
                energy = hostDrive.capStoredMWh;
            if (!hostDrive.TryDrainCapacitor((float)energy))
                return Text(JumpText.noChargeAtEntry);

            return null;
        }

        public string EntryPowerFailure()
        {
            return drive.hostDrive == null || drive.hostDrive.hasJumpPower ? null : Text(JumpText.powerAtEntry);
        }

        public static double AngleTo(IMyShipController seat, Vector3D direction)
        {
            double dot = MathHelper.Clamp(Vector3D.Dot(seat.WorldMatrix.Forward, direction), -1.0, 1.0);
            return MathHelper.ToDegrees(Math.Acos(dot));
        }

        public bool ObstacleScanTick(long ticks)
        {
            long id = drive.gridSystem?.mainGrid != null ? drive.gridSystem.mainGrid.EntityId & 0x7FFFFFFF : 0L;
            return (ticks + id) % 10 == 0;
        }

        public void ResetWatch()
        {
            fsdLossTicks = 0;
            controlLossTicks = 0;
        }

        public string TransitFailure(long ticks, Vector3D position, bool timed)
        {
            var mainGrid = drive.gridSystem?.mainGrid;
            var hostDrive = drive.hostDrive;
            if (mainGrid == null)
                return null;

            bool fsdIssue = hostDrive == null || hostDrive.block == null
                || !hostDrive.block.Enabled
                || !hostDrive.block.IsFunctional;

            if (fsdIssue)
                fsdLossTicks++;
            else
                fsdLossTicks = 0;

            bool scanTick = (ticks + (mainGrid.EntityId % 10)) % 10 == 0;

            long perf = timed ? FsdPerf.Begin() : 0L;
            bool powerLost = hostDrive != null && !hostDrive.hasJumpPower;
            if (timed) FsdPerf.End(FsdPerf.Section.transitPower, perf);

            if (fsdLossTicks >= 30)
                return Text(JumpText.transitOffline);
            if (powerLost)
                return Text(JumpText.transitPower);

            perf = timed ? FsdPerf.Begin() : 0L;
            if (scanTick)
            {
                if (HyperspaceSystem.InNaturalGravity(position))
                {
                    if (timed) FsdPerf.End(FsdPerf.Section.transitPlanet, perf);
                    return Text(JumpText.transitGravity);
                }

                BoundingBoxD transitBox = new BoundingBoxD(position - new Vector3D(50000), position + new Vector3D(50000));
                var transitPlanet = MyGamePruningStructure.GetClosestPlanet(ref transitBox);
                if (transitPlanet != null)
                {
                    Vector3D pCenter = transitPlanet.PositionComp.GetPosition();
                    Vector3D pSurf = transitPlanet.GetClosestSurfacePointGlobal(ref position);
                    double shipRadius = mainGrid.PositionComp.WorldAABB.HalfExtents.AbsMax();
                    double minSafeAlt = 500.0 + shipRadius;
                    double alt = (position - pCenter).Length() - (pSurf - pCenter).Length();
                    if (alt < minSafeAlt)
                    {
                        if (timed) FsdPerf.End(FsdPerf.Section.transitPlanet, perf);
                        return Text(JumpText.transitTerrain);
                    }
                }
            }
            if (timed) FsdPerf.End(FsdPerf.Section.transitPlanet, perf);

            perf = timed ? FsdPerf.Begin() : 0L;
            if (scanTick)
                controlLossTicks = HasSeatedPilot() ? 0 : controlLossTicks + 10;
            if (timed) FsdPerf.End(FsdPerf.Section.transitPilot, perf);

            if (controlLossTicks >= 30)
                return Text(JumpText.transitControl);

            return null;
        }

        public void StartBlackoutTimer(double seconds)
        {
            blackoutTicks = (int)(seconds * 60.0);
        }

        public bool BlackoutEnded()
        {
            if (blackoutTicks <= 0)
                return false;
            return --blackoutTicks == 0;
        }

        public void DropPhysics(double blackoutSeconds)
        {
            var mainGrid = drive.gridSystem?.mainGrid;
            if (mainGrid == null)
                return;

            drive.hostDrive?.StartBlackout(drive.gridSystem, blackoutSeconds);
            StartBlackoutTimer(blackoutSeconds);

            if (mainGrid.Physics != null)
            {
                float spinPitch = MyUtils.GetRandomSign() * MyUtils.GetRandomFloat(2.5f, 5.0f);
                float spinYaw = MyUtils.GetRandomSign() * MyUtils.GetRandomFloat(2.5f, 5.0f);
                float spinRoll = MyUtils.GetRandomSign() * MyUtils.GetRandomFloat(3.5f, 6.0f);
                mainGrid.Physics.AngularVelocity = new Vector3(spinPitch, spinYaw, spinRoll);

                Vector3D forward = mainGrid.WorldMatrix.Forward;
                Vector3D right = mainGrid.WorldMatrix.Right;
                Vector3D up = mainGrid.WorldMatrix.Up;
                Vector3D yeetDir = (forward * 0.8) + (right * MyUtils.GetRandomFloat(-0.6f, 0.6f)) + (up * MyUtils.GetRandomFloat(-0.6f, 0.6f));
                yeetDir.Normalize();

                mainGrid.Physics.LinearVelocity = (Vector3)(yeetDir * 100.0f);
            }
        }
    }
}