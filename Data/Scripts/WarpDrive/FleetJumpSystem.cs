using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using ProtoBuf;

namespace WarpDriveMod
{
    [ProtoContract]
    public enum FleetActionType
    {
        [ProtoEnum] createLobby,
        [ProtoEnum] join,
        [ProtoEnum] leave,
        [ProtoEnum] executeJump,
        [ProtoEnum] cancelLobby,
        [ProtoEnum] updateTarget
    }

    [ProtoContract]
    public class FleetJumpMessage
    {
        [ProtoMember(1)]
        public FleetActionType action { get; set; }

        [ProtoMember(2)]
        public long leaderGridId { get; set; }

        [ProtoMember(3)]
        public long memberGridId { get; set; }

        [ProtoMember(4)]
        public long sendingPlayerId { get; set; }

        [ProtoMember(5)]
        public int mode { get; set; }

        [ProtoMember(6)]
        public float jumpDistanceRatio { get; set; }

        [ProtoMember(7)]
        public bool hasGpsCoords { get; set; }

        [ProtoMember(8)]
        public Vector3D GpsCoords { get; set; }

        [ProtoMember(9)]
        public string gpsName { get; set; }

        [ProtoMember(11)]
        public double leaderJumpDistance { get; set; }

        [ProtoMember(12)]
        public long driveEntityId { get; set; }
    }

    public interface IFleetJumpDrive : IJumpDrive
    {
        IMyShipController cockpit { get; }
        Vector3D JumpDirection { get; }
        double jumpDistance { get; }
        float jumpDistanceRatio { get; set; }
        bool isFleetHolding { get; }
        double GetMaxJumpDistance();
        bool HasHumanPilot();
        bool CanInitiateJump(long playerId, bool checkAlignment);
        bool IsProximityDanger(MatrixD gridMatrix, MyCubeGrid warpGrid);
        void EnterFleetChargingLoop(long playerId);
        void RetargetFleetHold();
        void ExecuteFleetMemberJump(int staggerTicks, Vector3D relativeFormationOffset, Vector3D leaderJumpDirection, float syncJourneyDuration, long leaderGridId, MatrixD leaderDepartureOrientation, double leaderJumpDistance);
        void AbortJump(string reason);
    }

    public class FleetMemberInfo
    {
        public long gridEntityId;
        public long playerId;
        public string gridName;
    }

    public class FleetJumpLobby
    {
        public long leaderGridId;
        public long leaderPlayerId;
        public long leaderFactionId;
        public string leaderGridName;
        public Vector3D DepartureOrigin;
        public MatrixD DepartureOrientation;
        public HyperspaceSystem.JumpMode mode;
        public float jumpDistanceRatio;
        public Vector3D? TargetGpsCoords;
        public string targetGpsName;
        public double leaderJumpDistance;
        public double formationRadius;
        public List<FleetMemberInfo> Members = new List<FleetMemberInfo>();
        public HashSet<long> InTransitGridIds = new HashSet<long>();
        public bool isExecuting = false;
    }

    public static class FleetJumpSystem
    {
        public const double fleetScanRadius = 5000.0;
        public const double fleetRangeTolerance = 250.0;
        public const int fleetStaggerMinTicks = 15;
        public const int fleetStaggerMaxTicks = 600;

        public static int GetDynamicFleetStaggerTicks(int memberIndex, int totalMembers, long gridEntityId = 0L)
        {
            if (memberIndex <= 0) return 0;

            int idx = memberIndex;

            int stepTicks = MathHelper.Clamp((int)Math.Round(45.0 - ((double)(totalMembers - 2) * 1.65)), fleetStaggerMinTicks, 45);

            int jitterRange = Math.Min(3, Math.Max(1, stepTicks / 8));
            int seed = (int)((gridEntityId ^ (long)(idx * 7919)) & 0x7FFFFFFF);
            int jitter = (seed % (2 * jitterRange + 1)) - jitterRange;

            int delayTicks = (idx * stepTicks) + jitter;
            return MathHelper.Clamp(delayTicks, fleetStaggerMinTicks, fleetStaggerMaxTicks);
        }

        private static readonly Dictionary<long, FleetJumpLobby> ActiveLobbies = new Dictionary<long, FleetJumpLobby>();
        private static readonly Dictionary<long, long> GridToLeaderMap = new Dictionary<long, long>();

        public static void Unload()
        {
            ActiveLobbies.Clear();
            GridToLeaderMap.Clear();
        }

        public static bool IsGridInFleet(long gridId)
        {
            return GridToLeaderMap.ContainsKey(gridId);
        }

        public static bool FleetInTransit(long leaderId, HashSet<long> arrived)
        {
            FleetJumpLobby lobby;
            if (!ActiveLobbies.TryGetValue(leaderId, out lobby))
                return false;

            foreach (long gridId in lobby.InTransitGridIds)
            {
                if (!arrived.Contains(gridId))
                    return true;
            }
            return false;
        }

        public static long GetLeaderIdForGrid(long gridId)
        {
            long leaderId;
            if (GridToLeaderMap.TryGetValue(gridId, out leaderId))
                return leaderId;
            return 0L;
        }

        public static bool IsSameFleet(long gridA, long gridB, long knownLeaderId = 0L)
        {
            if (gridA == gridB) return true;

            long leaderA = knownLeaderId;
            if (leaderA == 0L)
                GridToLeaderMap.TryGetValue(gridA, out leaderA);

            long leaderB = 0L;
            GridToLeaderMap.TryGetValue(gridB, out leaderB);

            if ((leaderA != 0L && gridB == leaderA) || (leaderB != 0L && gridA == leaderB)) return true;
            if (leaderA != 0L && leaderB != 0L && leaderA == leaderB) return true;

            return false;
        }

        public static FleetJumpLobby GetLobbyForGrid(long gridId)
        {
            long leaderId;
            if (GridToLeaderMap.TryGetValue(gridId, out leaderId))
            {
                FleetJumpLobby lobby;
                if (ActiveLobbies.TryGetValue(leaderId, out lobby))
                    return lobby;
            }
            return null;
        }

        public static FleetJumpLobby GetLobbyByLeader(long leaderGridId)
        {
            FleetJumpLobby lobby;
            return ActiveLobbies.TryGetValue(leaderGridId, out lobby) ? lobby : null;
        }

        public static bool IsJumpLeader(long gridId)
        {
            return ActiveLobbies.ContainsKey(gridId);
        }

        public static FleetJumpLobby GetNearestFriendlyLobby(IMyCubeGrid grid, long playerId)
        {
            if (grid == null) return null;
            Vector3D pos = grid.PositionComp.GetPosition();
            long memberOwnerId = (grid.BigOwners != null && grid.BigOwners.Count > 0) ? grid.BigOwners[0] : playerId;
            long factionId = GetGridFactionId(grid);

            FleetJumpLobby nearestLobby = null;
            double nearestDist = fleetScanRadius;

            foreach (var kvp in ActiveLobbies)
            {
                var lobby = kvp.Value;
                if (lobby == null || lobby.isExecuting) continue;

                if (IsFriendlyFaction(lobby.leaderFactionId, factionId, lobby.leaderPlayerId, memberOwnerId))
                {
                    double dist = Vector3D.Distance(pos, lobby.DepartureOrigin);
                    if (dist <= nearestDist)
                    {
                        nearestDist = dist;
                        nearestLobby = lobby;
                    }
                }
            }
            return nearestLobby;
        }

        public static void InitiateFleetJump(IMyTerminalBlock block, long playerId)
        {
            var hs = FleetDriveOf(HyperspaceControls.GetWarpDrive(block));
            var mainGrid = hs?.gridSystem?.mainGrid;
            if (mainGrid == null) return;

            if (IsGridInFleet(mainGrid.EntityId))
            {
                var existingLobby = GetLobbyForGrid(mainGrid.EntityId);
                if (existingLobby != null && existingLobby.isExecuting)
                {
                    UnregisterFleetGrid(mainGrid.EntityId);
                }
                else if (existingLobby != null && !MyAPIGateway.Utilities.IsDedicated && FsdHud.IsReady)
                {
                    FsdHud.ToggleFleetMenu(existingLobby, mainGrid.EntityId);
                    return;
                }
                else if (IsJumpLeader(mainGrid.EntityId))
                {
                    if (existingLobby != null && !existingLobby.isExecuting && !MyAPIGateway.Utilities.IsDedicated)
                        TryEngageFleetJump(existingLobby);
                    return;
                }
                else
                {
                    CancelFleetJump(mainGrid.EntityId, playerId);
                    return;
                }
            }

            if (hs.hostDrive?.warpSystem != null && hs.hostDrive.warpSystem.StopOtherDriveMode(null, playerId))
                return;

            bool canJump;
            HudEvents.clientPress = true;
            try { canJump = hs.CanInitiateJump(playerId, false); }
            finally { HudEvents.clientPress = false; }
            if (!canJump) return;

            long leaderOwnerId = (mainGrid.BigOwners != null && mainGrid.BigOwners.Count > 0) ? mainGrid.BigOwners[0] : playerId;
            long factionId = GetGridFactionId(mainGrid);

            Vector3D originPos = mainGrid.PositionComp.GetPosition();
            foreach (var kvp in ActiveLobbies)
            {
                var existing = kvp.Value;
                if (existing == null || existing.isExecuting) continue;

                if (IsFriendlyFaction(existing.leaderFactionId, factionId, existing.leaderPlayerId, leaderOwnerId))
                {
                    double dist = Vector3D.Distance(existing.DepartureOrigin, originPos);
                    if (dist <= fleetScanRadius)
                    {
                        JoinFleetJump(mainGrid, playerId, hs);
                        return;
                    }
                }
            }

            double leaderPlannedDistance = (hs.mode == HyperspaceSystem.JumpMode.gpsWaypoint && hs.SelectedGpsCoords.HasValue)
                ? Vector3D.Distance(originPos, hs.SelectedGpsCoords.Value)
                : hs.GetCurrentManualDistance();

            var lobby = new FleetJumpLobby
            {
                leaderGridId = mainGrid.EntityId,
                leaderPlayerId = playerId,
                leaderFactionId = factionId,
                leaderGridName = mainGrid.DisplayName ?? "Leader Ship",
                DepartureOrigin = originPos,
                DepartureOrientation = mainGrid.WorldMatrix.GetOrientation(),
                mode = hs.mode,
                jumpDistanceRatio = hs.jumpDistanceRatio,
                TargetGpsCoords = hs.SelectedGpsCoords,
                targetGpsName = hs.selectedGpsName,
                leaderJumpDistance = leaderPlannedDistance,
                isExecuting = false
            };

            lobby.Members.Add(new FleetMemberInfo
            {
                gridEntityId = mainGrid.EntityId,
                playerId = playerId,
                gridName = lobby.leaderGridName
            });

            ActiveLobbies[mainGrid.EntityId] = lobby;
            GridToLeaderMap[mainGrid.EntityId] = mainGrid.EntityId;
            hs.fleetLeaderGridId = mainGrid.EntityId;

            hs.EnterFleetChargingLoop(playerId);

            var msg = new FleetJumpMessage
            {
                action = FleetActionType.createLobby,
                leaderGridId = mainGrid.EntityId,
                memberGridId = mainGrid.EntityId,
                sendingPlayerId = playerId,
                mode = (int)hs.mode,
                jumpDistanceRatio = hs.jumpDistanceRatio,
                hasGpsCoords = hs.SelectedGpsCoords.HasValue,
                GpsCoords = hs.SelectedGpsCoords ?? Vector3D.Zero,
                gpsName = hs.selectedGpsName ?? string.Empty,
                leaderJumpDistance = leaderPlannedDistance,
                driveEntityId = hs.hostDrive?.block?.EntityId ?? 0L
            };
            SendFleetMessage(msg);

            ScanAndInviteFriendlyShips(lobby);

            if (!MyAPIGateway.Utilities.IsDedicated && playerId == (MyAPIGateway.Session?.Player?.IdentityId ?? -1))
            {
                if (FsdHud.IsReady)
                    FsdHud.ToggleFleetMenu(lobby, mainGrid.EntityId);
            }
        }

        public static void InitiateFleetJoin(IMyTerminalBlock block, long playerId)
        {
            var hs = FleetDriveOf(HyperspaceControls.GetWarpDrive(block));
            var mainGrid = hs?.gridSystem?.mainGrid;
            if (mainGrid == null) return;

            if (IsGridInFleet(mainGrid.EntityId))
            {
                HudEvents.PostLocal("Already in a Fleet Jump formation.", 3000, "Red");
                return;
            }

            if (hs.hostDrive?.warpSystem != null && hs.hostDrive.warpSystem.StopOtherDriveMode(null, playerId))
                return;

            var nearbyLobby = GetNearestFriendlyLobby(mainGrid, playerId);
            if (nearbyLobby != null)
            {
                JoinFleetJump(mainGrid, playerId, hs);
            }
            else
            {
                HudEvents.PostLocal("No friendly Fleet Jump lobby found nearby.", 3000, "Red");
            }
        }

        public static double GetMemberAlignmentOffset(long gridId, FleetJumpLobby lobby)
        {
            if (lobby == null) return 0.0;
            var grid = MyEntities.GetEntityById(gridId) as MyCubeGrid;
            if (grid == null) return 999.0;

            IMyShipController cockpit = FindFleetDrive(gridId)?.cockpit;

            if (cockpit == null)
            {
                IMyRemoteControl rc = null;
                foreach (var fat in grid.GetFatBlocks())
                {
                    var c = fat as IMyCockpit;
                    if (c != null && c.IsFunctional)
                    {
                        if (c.Pilot != null) { cockpit = c; break; }
                        if (cockpit == null) cockpit = c;
                    }
                    var r = fat as IMyRemoteControl;
                    if (r != null && r.IsFunctional && rc == null) rc = r;
                }
                if (cockpit == null && rc != null) cockpit = rc;
            }

            MatrixD memberMatrix = (cockpit != null) ? cockpit.WorldMatrix : grid.WorldMatrix;
            Vector3D targetDir;
            if (lobby.mode == HyperspaceSystem.JumpMode.gpsWaypoint && lobby.TargetGpsCoords.HasValue)
            {
                targetDir = Vector3D.Normalize(lobby.TargetGpsCoords.Value - memberMatrix.Translation);
            }
            else
            {
                var leaderGrid = MyEntities.GetEntityById(lobby.leaderGridId) as MyCubeGrid;
                Vector3D leaderDir = Vector3D.Zero;
                if (leaderGrid != null && !leaderGrid.MarkedForClose)
                {
                    lobby.DepartureOrientation = leaderGrid.WorldMatrix.GetOrientation();
                    lobby.DepartureOrigin = leaderGrid.PositionComp.GetPosition();
                    
                    var leaderDrive = FindFleetDrive(lobby.leaderGridId);
                    if (leaderDrive != null && leaderDrive.JumpDirection.LengthSquared() > 0.001)
                        leaderDir = leaderDrive.JumpDirection;
                }
                targetDir = leaderDir.LengthSquared() > 0.001 ? leaderDir : lobby.DepartureOrientation.Forward;
            }

            double dot = MathHelper.Clamp(Vector3D.Dot(memberMatrix.Forward, targetDir), -1.0, 1.0);
            return MathHelper.ToDegrees(Math.Acos(dot));
        }

        private static void ScanAndInviteFriendlyShips(FleetJumpLobby lobby)
        {
            BoundingSphereD sphere = new BoundingSphereD(lobby.DepartureOrigin, fleetScanRadius);
            List<IMyEntity> entities = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere);
            if (entities == null || entities.Count == 0) return;

            long leaderPlayerId = lobby.leaderPlayerId;

            foreach (var ent in entities)
            {
                var grid = ent as MyCubeGrid;
                if (grid == null || grid.EntityId == lobby.leaderGridId || grid.MarkedForClose) continue;

                if (!IsFriendlyGrid(grid, leaderPlayerId, lobby.leaderFactionId)) continue;

                WarpDrive drive = null;
                foreach (var fat in grid.GetFatBlocks())
                {
                    drive = fat?.GameLogic?.GetAs<WarpDrive>();
                    if (drive != null && drive.block != null && drive.block.IsFunctional && (drive.supportsHyperspace || drive.isCapitalFSD))
                        break;
                    drive = null;
                }

                var fleetDrive = FleetDriveOf(drive);
                if (fleetDrive != null)
                {
                    bool hasSeatedPilot = false;
                    bool hasWorkingRemoteControl = false;
                    bool hasActiveRemotePilot = false;

                    foreach (var fat in grid.GetFatBlocks())
                    {
                        var cockpit = fat as IMyCockpit;
                        if (cockpit?.Pilot != null)
                            hasSeatedPilot = true;

                        var rc = fat as IMyRemoteControl;
                        if (rc != null && rc.IsFunctional)
                        {
                            hasWorkingRemoteControl = true;
                            if (rc.IsUnderControl)
                                hasActiveRemotePilot = true;
                        }
                    }

                    if (hasSeatedPilot || hasActiveRemotePilot)
                    {
                    }
                    else if (hasWorkingRemoteControl)
                    {
                        JoinFleetJump(grid, leaderPlayerId, fleetDrive);
                    }
                }
            }
        }

        public static void SetFleetTarget(FleetJumpLobby lobby, HyperspaceSystem.JumpMode mode, Vector3D? gpsCoords, string gpsName, float rangeRatio, long playerId)
        {
            if (lobby == null || lobby.isExecuting)
                return;

            rangeRatio = MathHelper.Clamp(rangeRatio, 0f, 1f);
            var leaderHs = FindFleetDrive(lobby.leaderGridId);
            var leaderGrid = MyEntities.GetEntityById(lobby.leaderGridId) as MyCubeGrid;
            double distance = lobby.leaderJumpDistance;
            if (leaderHs != null && leaderGrid != null)
            {
                if (mode == HyperspaceSystem.JumpMode.gpsWaypoint && gpsCoords.HasValue)
                {
                    distance = Vector3D.Distance(leaderGrid.PositionComp.GetPosition(), gpsCoords.Value);
                }
                else
                {
                    leaderHs.jumpDistanceRatio = rangeRatio;
                    distance = FleetManualDistance(lobby);
                }
            }

            ApplyFleetTarget(lobby, mode, gpsCoords, gpsName, rangeRatio, distance);

            SendFleetMessage(new FleetJumpMessage
            {
                action = FleetActionType.updateTarget,
                leaderGridId = lobby.leaderGridId,
                sendingPlayerId = playerId,
                mode = (int)mode,
                jumpDistanceRatio = rangeRatio,
                hasGpsCoords = gpsCoords.HasValue,
                GpsCoords = gpsCoords ?? Vector3D.Zero,
                gpsName = gpsName ?? string.Empty,
                leaderJumpDistance = distance
            });
        }

        private static void ApplyFleetTarget(FleetJumpLobby lobby, HyperspaceSystem.JumpMode mode, Vector3D? gpsCoords, string gpsName, float rangeRatio, double leaderDistance)
        {
            bool gps = mode == HyperspaceSystem.JumpMode.gpsWaypoint && gpsCoords.HasValue;
            lobby.mode = gps ? HyperspaceSystem.JumpMode.gpsWaypoint : HyperspaceSystem.JumpMode.manualDistance;
            lobby.TargetGpsCoords = gps ? gpsCoords : null;
            lobby.targetGpsName = gps ? gpsName : string.Empty;
            lobby.jumpDistanceRatio = rangeRatio;
            lobby.leaderJumpDistance = leaderDistance;

            foreach (var member in lobby.Members)
            {
                var hs = FindFleetDrive(member.gridEntityId);
                if (hs == null)
                    continue;

                hs.mode = lobby.mode;
                hs.jumpDistanceRatio = rangeRatio;
                hs.SelectedGpsCoords = lobby.TargetGpsCoords;
                hs.selectedGpsName = lobby.targetGpsName;
                hs.RetargetFleetHold();
            }
        }

        public static IFleetJumpDrive FleetDriveOf(WarpDrive drive)
        {
            if (drive == null)
                return null;
            return drive.isCapitalFSD ? (IFleetJumpDrive)drive.capitalFSD : drive.supportsHyperspace ? drive.hyperspace : null;
        }

        public static IFleetJumpDrive FleetDriveById(long driveEntityId)
        {
            return FleetDriveOf((MyEntities.GetEntityById(driveEntityId) as MyCubeBlock)?.GameLogic?.GetAs<WarpDrive>());
        }

        public static IFleetJumpDrive FindFleetDrive(long gridId)
        {
            var grid = MyEntities.GetEntityById(gridId) as MyCubeGrid;
            if (grid == null)
                return null;

            foreach (var fat in grid.GetFatBlocks())
            {
                var warpSystem = fat?.GameLogic?.GetAs<WarpDrive>()?.warpSystem;
                if (warpSystem == null)
                    continue;
                if (warpSystem.capitalFSD != null && (warpSystem.hyperspace == null || warpSystem.capitalFSD.fleetLeaderGridId != 0L))
                    return warpSystem.capitalFSD;
                if (warpSystem.hyperspace != null)
                    return warpSystem.hyperspace;
            }
            return null;
        }

        public static double FleetMaxDistance(FleetJumpLobby lobby)
        {
            double max = FindFleetDrive(lobby.leaderGridId)?.hostDrive?.MaxJumpRange() ?? HyperspaceSystem.hardMaxJumpDistance;
            foreach (var member in lobby.Members)
            {
                if (!(FindFleetDrive(member.gridEntityId) is CapitalFSD))
                    return Math.Min(max, HyperspaceSystem.hardMaxJumpDistance);
            }
            return max;
        }

        public static double FleetManualDistance(FleetJumpLobby lobby)
        {
            double max = Math.Max(HyperspaceSystem.minJumpDistance, FleetMaxDistance(lobby));
            float ratio = FindFleetDrive(lobby.leaderGridId)?.jumpDistanceRatio ?? lobby.jumpDistanceRatio;
            return HyperspaceSystem.minJumpDistance + (max - HyperspaceSystem.minJumpDistance) * MathHelper.Clamp(ratio, 0f, 1f);
        }

        private static void RefreshFleetDistance(FleetJumpLobby lobby)
        {
            if (lobby.mode == HyperspaceSystem.JumpMode.gpsWaypoint)
                return;

            double distance = FleetManualDistance(lobby);
            if (Math.Abs(distance - lobby.leaderJumpDistance) > 1.0)
                ApplyFleetTarget(lobby, lobby.mode, lobby.TargetGpsCoords, lobby.targetGpsName, lobby.jumpDistanceRatio, distance);
        }

        public static IMyShipController AnyShipController(GridSystem gridSystem)
        {
            foreach (var block in gridSystem.mainGrid.GetFatBlocks())
            {
                var sc = block as IMyShipController;
                if (sc != null && sc.IsFunctional)
                    return sc;
            }
            return null;
        }

        public static void UpdateFleetDroneAutoSteer(IFleetJumpDrive drive)
        {
            var gridSystem = drive.gridSystem;
            if (!drive.isFleetHolding || !NetAuthority.isAuthority || gridSystem?.mainGrid == null || gridSystem.gridGroup == null || drive.HasHumanPilot())
                return;

            var mainGrid = gridSystem.mainGrid;
            var cockpit = drive.cockpit;
            MatrixD refMatrix = (cockpit != null) ? cockpit.WorldMatrix : mainGrid.WorldMatrix;

            Vector3D targetDir = Vector3D.Zero;
            var lobby = GetLobbyForGrid(mainGrid.EntityId);
            if (lobby != null)
            {
                targetDir = (lobby.mode == HyperspaceSystem.JumpMode.gpsWaypoint && lobby.TargetGpsCoords.HasValue)
                    ? Vector3D.Normalize(lobby.TargetGpsCoords.Value - refMatrix.Translation)
                    : (lobby.DepartureOrientation.Forward);
            }
            else
            {
                if (drive.JumpDirection.LengthSquared() > 0.001)
                    targetDir = drive.JumpDirection;
                else if (drive.SelectedGpsCoords.HasValue)
                {
                    targetDir = Vector3D.Normalize(drive.SelectedGpsCoords.Value - refMatrix.Translation);
                }
                else
                {
                    targetDir = refMatrix.Forward;
                }
            }

            if (targetDir.LengthSquared() < 0.001)
                return;

            double angleRad = Math.Acos(MathHelper.Clamp(Vector3D.Dot(refMatrix.Forward, targetDir), -1.0, 1.0));
            if (MathHelper.ToDegrees(angleRad) <= 1.0)
                return;

            Vector3D axisWorld = Vector3D.Cross(refMatrix.Forward, targetDir);
            if (axisWorld.LengthSquared() < 1e-12)
                axisWorld = refMatrix.Up;
            axisWorld = Vector3D.Normalize(axisWorld);

            double speed = MathHelper.Clamp(angleRad * 2.5, 0.2, 3.0);
            double step = Math.Min(angleRad, speed / 60.0);

            MatrixD pose = mainGrid.WorldMatrix;
            Vector3D position = pose.Translation;
            pose.Translation = Vector3D.Zero;
            pose = pose * MatrixD.CreateFromAxisAngle(axisWorld, step);
            pose.Translation = position;
            HyperspaceSystem.TeleportWithRotation(mainGrid, pose);

            if (mainGrid.Physics != null)
                mainGrid.Physics.AngularVelocity = Vector3.Zero;
        }

        internal static void FleetPath(Vector3D origin, MatrixD depOrientation, Vector3D leaderDir, Vector3D formationOffset, HyperspaceSystem.JumpMode mode, Vector3D? gpsCoords, ref double distance, out Vector3D direction, out Vector3D destination)
        {
            bool gps = mode == HyperspaceSystem.JumpMode.gpsWaypoint && gpsCoords.HasValue;
            if (leaderDir.LengthSquared() > 0.001)
                direction = leaderDir;
            else if (gps)
                direction = Vector3D.Normalize(gpsCoords.Value - origin);
            else
                direction = depOrientation.Forward;

            if (gps)
            {
                destination = gpsCoords.Value;
                if (formationOffset != Vector3D.Zero)
                    destination += Vector3D.TransformNormal(formationOffset, depOrientation);
                distance = Vector3D.Distance(origin, destination);
            }
            else
            {
                destination = origin + (direction * distance);
            }
        }

        public static bool TryEngageFleetJump(FleetJumpLobby lobby)
        {
            if (lobby == null || lobby.isExecuting)
                return false;

            double fleetMax = FleetMaxDistance(lobby);
            if (lobby.leaderJumpDistance > fleetMax + 1.0)
            {
                HudEvents.PostLocal($"Cannot jump: target is beyond the fleet's range ({fleetMax / 1000.0:N0}km)!", 4000, "Red");
                return false;
            }

            for (int i = 0; i < lobby.Members.Count; i++)
            {
                var m = lobby.Members[i];
                var memberHs = FindFleetDrive(m.gridEntityId);
                var memberCapital = memberHs as CapitalFSD;
                if (memberCapital != null && !memberCapital.fleetChargeDone)
                {
                    HudEvents.PostLocal($"Cannot jump: {m.gridName}'s capital FS Drive is still charging!", 4000, "Red");
                    return false;
                }

                double offset = GetMemberAlignmentOffset(m.gridEntityId, lobby);
                if (offset > HyperspaceSystem.alignmentToleranceDeg)
                {
                    bool leftBehind = i > 0 && memberHs != null && !memberHs.HasHumanPilot();
                    if (!leftBehind)
                    {
                        HudEvents.PostLocal($"Cannot jump: {m.gridName} is not aligned (Offset: {offset:F1}°, Max {HyperspaceSystem.alignmentToleranceDeg:F1}°)", 4000, "Red");
                        return false;
                    }
                }
            }

            ConfirmAndExecuteFleetJump(lobby.leaderGridId, lobby.leaderPlayerId);
            return true;
        }

        public static void JoinFleetJump(IMyCubeGrid memberGrid, long playerId, IFleetJumpDrive pressedDrive = null)
        {
            if (memberGrid == null) return;
            if (IsGridInFleet(memberGrid.EntityId)) return;

            FleetJumpLobby targetLobby = null;
            double nearestDist = fleetScanRadius;

            Vector3D memberPos = memberGrid.PositionComp.GetPosition();
            long memberOwnerId = (memberGrid.BigOwners != null && memberGrid.BigOwners.Count > 0) ? memberGrid.BigOwners[0] : playerId;
            long memberFactionId = GetGridFactionId(memberGrid);

            foreach (var kvp in ActiveLobbies)
            {
                var lobby = kvp.Value;
                if (lobby.isExecuting) continue;

                if (IsFriendlyFaction(lobby.leaderFactionId, memberFactionId, lobby.leaderPlayerId, memberOwnerId))
                {
                    double dist = Vector3D.Distance(memberPos, lobby.DepartureOrigin);
                    if (dist <= nearestDist)
                    {
                        nearestDist = dist;
                        targetLobby = lobby;
                    }
                }
            }

            if (targetLobby == null)
                return;

            var hs = pressedDrive ?? FindFleetDrive(memberGrid.EntityId);
            if (hs == null)
                return;

            double memberMaxDist = hs.GetMaxJumpDistance();
            double requiredDist = targetLobby.leaderJumpDistance;
            if (!(hs is CapitalFSD) && requiredDist > HyperspaceSystem.hardMaxJumpDistance)
            {
                if (targetLobby.mode == HyperspaceSystem.JumpMode.gpsWaypoint)
                {
                    HudEvents.PostLocal($"Fleet target is beyond standard FS Drive range ({HyperspaceSystem.hardMaxJumpDistance / 1000.0:N0}km)!", 4000, "Red");
                    return;
                }
                requiredDist = HyperspaceSystem.hardMaxJumpDistance;
            }

            if (memberMaxDist + fleetRangeTolerance < requiredDist || !hs.hostDrive.HasEnergyForJump(requiredDist - fleetRangeTolerance))
            {
                HudEvents.PostLocal($"INSUFFICIENT FS DRIVE RANGE! (Need: {requiredDist / 1000.0:N0}km, Max: {memberMaxDist / 1000.0:N0}km)", 4000, "Red");
                return;
            }

            int staggerIndex = targetLobby.Members.Count;

            var memberInfo = new FleetMemberInfo
            {
                gridEntityId = memberGrid.EntityId,
                playerId = playerId,
                gridName = memberGrid.DisplayName ?? $"Wing Ship {staggerIndex}"
            };

            targetLobby.Members.Add(memberInfo);
            GridToLeaderMap[memberGrid.EntityId] = targetLobby.leaderGridId;
            RefreshFleetDistance(targetLobby);

            hs.fleetLeaderGridId = targetLobby.leaderGridId;
            hs.mode = targetLobby.mode;
            hs.jumpDistanceRatio = targetLobby.jumpDistanceRatio;
            hs.SelectedGpsCoords = targetLobby.TargetGpsCoords;
            hs.selectedGpsName = targetLobby.targetGpsName;

            hs.EnterFleetChargingLoop(playerId);

            var msg = new FleetJumpMessage
            {
                action = FleetActionType.join,
                leaderGridId = targetLobby.leaderGridId,
                memberGridId = memberGrid.EntityId,
                sendingPlayerId = playerId,
                driveEntityId = hs.hostDrive?.block?.EntityId ?? 0L
            };
            SendFleetMessage(msg);

            HudEvents.PostLocal($"Joined {targetLobby.leaderGridName}'s Fleet Jump!", 3000, "White");
        }

        public static void CancelFleetJump(long gridId, long playerId, string reason = null)
        {
            long leaderId;
            if (!GridToLeaderMap.TryGetValue(gridId, out leaderId)) return;

            FleetJumpLobby lobby;
            if (!ActiveLobbies.TryGetValue(leaderId, out lobby)) return;

            if (gridId == leaderId)
            {
                ActiveLobbies.Remove(leaderId);

                foreach (var member in lobby.Members)
                {
                    GridToLeaderMap.Remove(member.gridEntityId);
                    var memberDrive = FindFleetDrive(member.gridEntityId);
                    if (memberDrive != null && memberDrive.isFleetHolding)
                        memberDrive.AbortJump(reason ?? "FLEET JUMP DISBANDED BY LEADER");
                }

                var msg = new FleetJumpMessage
                {
                    action = FleetActionType.cancelLobby,
                    leaderGridId = leaderId,
                    sendingPlayerId = playerId
                };
                SendFleetMessage(msg);
            }
            else
            {
                var leaving = lobby.Members.Find(m => m.gridEntityId == gridId);
                bool removedByLeader = leaving != null && playerId != 0L && playerId != leaving.playerId && playerId == lobby.leaderPlayerId;
                GridToLeaderMap.Remove(gridId);
                lobby.Members.RemoveAll(m => m.gridEntityId == gridId);

                if (lobby.isExecuting)
                {
                    lobby.InTransitGridIds.Remove(gridId);
                    CloseLobbyIfLanded(leaderId, lobby);
                }

                var leavingDrive = FindFleetDrive(gridId);
                if (leavingDrive != null && leavingDrive.isFleetHolding)
                    leavingDrive.AbortJump(reason ?? (removedByLeader ? "REMOVED FROM FLEET JUMP BY THE LEADER" : "LEFT FLEET JUMP"));

                var msg = new FleetJumpMessage
                {
                    action = FleetActionType.leave,
                    leaderGridId = leaderId,
                    memberGridId = gridId,
                    sendingPlayerId = playerId
                };
                SendFleetMessage(msg);
            }
        }

        public static void ConfirmAndExecuteFleetJump(long leaderGridId, long playerId)
        {
            FleetJumpLobby lobby;
            if (!ActiveLobbies.TryGetValue(leaderGridId, out lobby) || lobby.isExecuting) return;

            var leaderGrid = MyEntities.GetEntityById(leaderGridId) as MyCubeGrid;
            if (leaderGrid == null || leaderGrid.MarkedForClose) return;

            var leaderHs = FindFleetDrive(leaderGridId);

            if (leaderHs != null && leaderHs.IsProximityDanger(leaderGrid.WorldMatrix, leaderGrid))
            {
                HudEvents.PostLocal("Cannot jump: Leader path is obstructed by a proximity hazard!", 4000, "Red");
                return;
            }

            double leaderOffset = GetMemberAlignmentOffset(leaderGridId, lobby);
            if (leaderOffset > HyperspaceSystem.alignmentToleranceDeg)
            {
                HudEvents.PostLocal($"Cannot jump: Align leader ship with target! (Offset: {leaderOffset:F1}°, Max {HyperspaceSystem.alignmentToleranceDeg:F1}°)", 4000, "Red");
                return;
            }

            for (int i = lobby.Members.Count - 1; i >= 1; i--)
            {
                var m = lobby.Members[i];
                var memberHs = FindFleetDrive(m.gridEntityId);

                double offset = GetMemberAlignmentOffset(m.gridEntityId, lobby);
                if (offset > HyperspaceSystem.alignmentToleranceDeg)
                {
                    bool isManned = memberHs != null && memberHs.HasHumanPilot();
                    if (isManned)
                    {
                        HudEvents.PostLocal($"Cannot jump: {m.gridName} is not aligned (Offset: {offset:F1}°, Max {HyperspaceSystem.alignmentToleranceDeg:F1}°)", 4000, "Red");
                        return;
                    }
                    else
                    {
                        HudEvents.PostLocal($"{m.gridName} was not aligned ({offset:F1}°) and was left behind.", 4000, "White");
                        CancelFleetJump(m.gridEntityId, playerId, "FLEET JUMP LEFT BEHIND - FAILED ALIGNMENT");
                    }
                }
            }

            lobby.isExecuting = true;

            var msg = new FleetJumpMessage
            {
                action = FleetActionType.executeJump,
                leaderGridId = leaderGridId,
                sendingPlayerId = playerId,
                mode = (int)lobby.mode,
                jumpDistanceRatio = lobby.jumpDistanceRatio,
                hasGpsCoords = lobby.TargetGpsCoords.HasValue,
                GpsCoords = lobby.TargetGpsCoords ?? Vector3D.Zero,
                gpsName = lobby.targetGpsName ?? string.Empty,
                leaderJumpDistance = lobby.leaderJumpDistance
            };
            SendFleetMessage(msg);

            ExecuteFleetJumpLocally(lobby);
        }

        public static void ExecuteFleetJumpLocally(FleetJumpLobby lobby)
        {
            if (lobby == null) return;

            var leaderGrid = MyEntities.GetEntityById(lobby.leaderGridId) as MyCubeGrid;
            var leaderHs = leaderGrid != null ? FindFleetDrive(lobby.leaderGridId) : null;

            if (leaderHs == null) return;

            lobby.DepartureOrientation = leaderGrid.WorldMatrix.GetOrientation();
            if (lobby.leaderJumpDistance <= 0.0)
                lobby.leaderJumpDistance = leaderHs.jumpDistance;

            float leaderJourneyDuration = HyperspaceSystem.CalculateJourneyTime(lobby.leaderJumpDistance);

            Vector3D leaderDir = leaderHs.JumpDirection.LengthSquared() > 0.001 ? leaderHs.JumpDirection : leaderGrid.WorldMatrix.Forward;

            var members = new List<FleetMemberInfo>(lobby.Members);
            Vector3D leaderPos = leaderGrid.PositionComp.GetPosition();

            double formationRadius = 0.0;
            for (int i = 1; i < members.Count; i++)
            {
                var formationGrid = MyEntities.GetEntityById(members[i].gridEntityId) as MyCubeGrid;
                if (formationGrid != null && !formationGrid.MarkedForClose)
                    formationRadius = Math.Max(formationRadius, Vector3D.Distance(formationGrid.PositionComp.GetPosition(), leaderPos));
            }
            lobby.formationRadius = Math.Min(formationRadius, fleetScanRadius);

            int capitalWaitTicks = 0;
            foreach (var member in members)
            {
                if (FindFleetDrive(member.gridEntityId) is CapitalFSD)
                    capitalWaitTicks = (int)((1f + CapitalFSD.jumpInSeconds - HyperspaceSystem.countdownSeconds) * 60f);
            }

            leaderHs.ExecuteFleetMemberJump(leaderHs is CapitalFSD ? 0 : capitalWaitTicks, Vector3D.Zero, leaderDir, leaderJourneyDuration, lobby.leaderGridId, lobby.DepartureOrientation, lobby.leaderJumpDistance);
            if (leaderHs.jumpDistance > 1.0)
                lobby.leaderJumpDistance = leaderHs.jumpDistance;

            MatrixD leaderInv = MatrixD.Invert(lobby.DepartureOrientation);

            lobby.InTransitGridIds.Clear();
            lobby.InTransitGridIds.Add(lobby.leaderGridId);
            GridToLeaderMap[lobby.leaderGridId] = lobby.leaderGridId;

            for (int i = 1; i < members.Count; i++)
            {
                var member = members[i];
                var memberGrid = MyEntities.GetEntityById(member.gridEntityId) as MyCubeGrid;
                if (memberGrid == null || memberGrid.MarkedForClose) continue;

                Vector3D memberPos = memberGrid.PositionComp.GetPosition();
                double distToLeader = Vector3D.Distance(memberPos, leaderPos);

                var memberHs = FindFleetDrive(member.gridEntityId);
                if (memberHs == null) continue;

                if (distToLeader > fleetScanRadius)
                {
                    memberHs.AbortJump("FLEET JUMP ABORTED - EXCEEDED 5km SECTOR LIMIT");
                    continue;
                }

                Vector3D relWorld = memberPos - leaderPos;
                Vector3D relLocal = Vector3D.TransformNormal(relWorld, leaderInv);

                    double mMaxDist = memberHs.GetMaxJumpDistance();

                    if (mMaxDist + fleetRangeTolerance < lobby.leaderJumpDistance || !memberHs.hostDrive.HasEnergyForJump(lobby.leaderJumpDistance - fleetRangeTolerance))
                    {
                memberHs.AbortJump("FLEET JUMP ABORTED - INSUFFICIENT FS DRIVE RANGE");
                continue;
                    }

                    if (memberHs.IsProximityDanger(memberGrid.WorldMatrix, memberGrid))
                    {
                        memberHs.AbortJump("FLEET JUMP ABORTED - PROXIMITY HAZARD DETECTED");
                        continue;
                    }

                    int staggerTicks = GetDynamicFleetStaggerTicks(i, members.Count, member.gridEntityId) + (memberHs is CapitalFSD ? 0 : capitalWaitTicks);

                    lobby.InTransitGridIds.Add(member.gridEntityId);
                    GridToLeaderMap[member.gridEntityId] = lobby.leaderGridId;

                    memberHs.ExecuteFleetMemberJump(staggerTicks, relLocal, leaderDir, leaderJourneyDuration, lobby.leaderGridId, lobby.DepartureOrientation, lobby.leaderJumpDistance);
            }
        }

        public static void UnregisterFleetGrid(long gridId)
        {
            long leaderId;
            if (!GridToLeaderMap.TryGetValue(gridId, out leaderId))
                return;

            FleetJumpLobby lobby;
            if (ActiveLobbies.TryGetValue(leaderId, out lobby))
            {
                lobby.InTransitGridIds.Remove(gridId);

                CloseLobbyIfLanded(leaderId, lobby);
            }
            else
            {
                GridToLeaderMap.Remove(gridId);
            }
        }

        private static void CloseLobbyIfLanded(long leaderId, FleetJumpLobby lobby)
        {
            if (lobby.InTransitGridIds.Count > 0)
                return;

            foreach (var member in lobby.Members)
            {
                GridToLeaderMap.Remove(member.gridEntityId);
            }
            GridToLeaderMap.Remove(leaderId);
            ActiveLobbies.Remove(leaderId);
        }

        public static void HandleNetworkMessage(FleetJumpMessage msg)
        {
            if (msg == null) return;

            switch (msg.action)
            {
                case FleetActionType.createLobby:
                    if (!ActiveLobbies.ContainsKey(msg.leaderGridId))
                    {
                        var leaderGrid = MyEntities.GetEntityById(msg.leaderGridId) as MyCubeGrid;
                        if (leaderGrid != null)
                        {
                            long factionId = GetGridFactionId(leaderGrid);
                            var lobby = new FleetJumpLobby
                            {
                                leaderGridId = msg.leaderGridId,
                                leaderPlayerId = msg.sendingPlayerId,
                                leaderFactionId = factionId,
                                leaderGridName = leaderGrid.DisplayName ?? "Leader Ship",
                                DepartureOrigin = leaderGrid.PositionComp.GetPosition(),
                                DepartureOrientation = leaderGrid.WorldMatrix.GetOrientation(),
                                mode = (HyperspaceSystem.JumpMode)msg.mode,
                                jumpDistanceRatio = msg.jumpDistanceRatio,
                                TargetGpsCoords = msg.hasGpsCoords ? (Vector3D?)msg.GpsCoords : null,
                                targetGpsName = msg.gpsName,
                                leaderJumpDistance = msg.leaderJumpDistance,
                                isExecuting = false
                            };

                            lobby.Members.Add(new FleetMemberInfo
                            {
                                gridEntityId = msg.leaderGridId,
                                playerId = msg.sendingPlayerId,
                                gridName = lobby.leaderGridName
                            });

                            ActiveLobbies[msg.leaderGridId] = lobby;
                            GridToLeaderMap[msg.leaderGridId] = msg.leaderGridId;

                            var hs = FleetDriveById(msg.driveEntityId) ?? FindFleetDrive(msg.leaderGridId);
                            if (hs != null)
                            {
                                    hs.fleetLeaderGridId = msg.leaderGridId;
                                    hs.mode = lobby.mode;
                                    hs.jumpDistanceRatio = lobby.jumpDistanceRatio;
                                    hs.SelectedGpsCoords = lobby.TargetGpsCoords;
                                    hs.selectedGpsName = lobby.targetGpsName;
                                    hs.EnterFleetChargingLoop(msg.sendingPlayerId);
                            }

                            NotifyLocalPlayerOfInvite(lobby);
                        }
                    }
                    if (MyAPIGateway.Multiplayer.IsServer)
                    {
                        byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
                        MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.fleetJumpPacket, data);
                    }
                    break;

                case FleetActionType.join:
                    FleetJumpLobby joinLobby;
                    if (ActiveLobbies.TryGetValue(msg.leaderGridId, out joinLobby))
                    {
                        if (!GridToLeaderMap.ContainsKey(msg.memberGridId))
                        {
                            var memberGrid = MyEntities.GetEntityById(msg.memberGridId) as MyCubeGrid;
                            if (memberGrid != null)
                            {
                                joinLobby.Members.Add(new FleetMemberInfo
                                {
                                    gridEntityId = msg.memberGridId,
                                    playerId = msg.sendingPlayerId,
                                    gridName = memberGrid.DisplayName ?? $"Wing Ship {joinLobby.Members.Count}"
                                });
                                GridToLeaderMap[msg.memberGridId] = msg.leaderGridId;
                                RefreshFleetDistance(joinLobby);

                                var hs = FleetDriveById(msg.driveEntityId) ?? FindFleetDrive(msg.memberGridId);
                                if (hs != null)
                                {
                                    hs.fleetLeaderGridId = msg.leaderGridId;
                                    hs.mode = joinLobby.mode;
                                    hs.jumpDistanceRatio = joinLobby.jumpDistanceRatio;
                                    hs.SelectedGpsCoords = joinLobby.TargetGpsCoords;
                                    hs.selectedGpsName = joinLobby.targetGpsName;
                                    hs.EnterFleetChargingLoop(msg.sendingPlayerId);
                                }
                            }
                        }
                    }
                    if (MyAPIGateway.Multiplayer.IsServer)
                    {
                        byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
                        MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.fleetJumpPacket, data);
                    }
                    break;

                case FleetActionType.leave:
                    CancelFleetJump(msg.memberGridId, msg.sendingPlayerId);
                    if (MyAPIGateway.Multiplayer.IsServer)
                    {
                        byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
                        MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.fleetJumpPacket, data);
                    }
                    break;

                case FleetActionType.cancelLobby:
                    CancelFleetJump(msg.leaderGridId, msg.sendingPlayerId);
                    if (MyAPIGateway.Multiplayer.IsServer)
                    {
                        byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
                        MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.fleetJumpPacket, data);
                    }
                    break;

                case FleetActionType.updateTarget:
                    FleetJumpLobby targetLobby;
                    if (ActiveLobbies.TryGetValue(msg.leaderGridId, out targetLobby) && !targetLobby.isExecuting)
                    {
                        ApplyFleetTarget(targetLobby, (HyperspaceSystem.JumpMode)msg.mode, msg.hasGpsCoords ? (Vector3D?)msg.GpsCoords : null,
                            msg.gpsName, msg.jumpDistanceRatio, msg.leaderJumpDistance);
                    }
                    if (MyAPIGateway.Multiplayer.IsServer)
                    {
                        byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
                        MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.fleetJumpPacket, data);
                    }
                    break;

                case FleetActionType.executeJump:
                    if (MyAPIGateway.Multiplayer.IsServer)
                    {
                        byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
                        MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.fleetJumpPacket, data);
                    }
                    FleetJumpLobby execLobby;
                    if (ActiveLobbies.TryGetValue(msg.leaderGridId, out execLobby))
                    {
                        execLobby.isExecuting = true;
                        ExecuteFleetJumpLocally(execLobby);
                    }
                    break;
            }
        }

        private static void SendFleetMessage(FleetJumpMessage msg)
        {
            byte[] data = MyAPIGateway.Utilities.SerializeToBinary(msg);
            if (MyAPIGateway.Multiplayer.IsServer)
            {
                MyAPIGateway.Multiplayer.SendMessageToOthers(WarpDriveSession.fleetJumpPacket, data);
            }
            else
            {
                MyAPIGateway.Multiplayer.SendMessageToServer(WarpDriveSession.fleetJumpPacket, data);
            }
        }

        private static void NotifyLocalPlayerOfInvite(FleetJumpLobby lobby)
        {
            IMyPlayer local = MyAPIGateway.Session?.Player;
            if (local == null || MyAPIGateway.Utilities.IsDedicated || local.IdentityId == lobby.leaderPlayerId)
                return;

            var seat = local.Character?.Parent as IMyCubeBlock;
            IMyCubeGrid grid = seat?.CubeGrid;
            if (grid == null || grid.EntityId == lobby.leaderGridId || IsGridInFleet(grid.EntityId))
                return;

            if (GetNearestFriendlyLobby(grid, local.IdentityId) != lobby)
                return;

            string targetText = lobby.mode == HyperspaceSystem.JumpMode.gpsWaypoint ? lobby.targetGpsName : "Manual Vector";
            HudEvents.Post(0L, 0L, $"[FLEET JUMP] {lobby.leaderGridName} inviting to {targetText}. Use 'Fleet Jump' to Join.", HudSeverity.Info, HudRoute.Local, 5f);
        }

        private static long GetGridFactionId(IMyCubeGrid grid)
        {
            if (grid?.BigOwners != null && grid.BigOwners.Count > 0)
            {
                var faction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(grid.BigOwners[0]);
                return faction?.FactionId ?? 0L;
            }
            return 0L;
        }

        private static bool IsFriendlyGrid(IMyCubeGrid grid, long leaderPlayerId, long leaderFactionId)
        {
            if (grid == null) return false;

            if (!MyAPIGateway.Multiplayer.MultiplayerActive && (grid.BigOwners == null || grid.BigOwners.Count == 0))
                return true;

            long gridFactionId = GetGridFactionId(grid);
            if (grid.BigOwners != null && grid.BigOwners.Count > 0)
            {
                foreach (var owner in grid.BigOwners)
                {
                    if (IsFriendlyFaction(leaderFactionId, gridFactionId, leaderPlayerId, owner))
                        return true;
                }
            }
            else if (leaderFactionId == 0 && gridFactionId == 0)
            {
                return true;
            }

            return false;
        }

        private static bool IsFriendlyFaction(long fac1, long fac2, long p1, long p2)
        {
            if (p1 != 0 && p1 == p2) return true;

            if (fac1 != 0 && fac1 == fac2) return true;

            if (fac1 != 0 && fac2 != 0)
            {
                var rel = MyAPIGateway.Session.Factions.GetRelationBetweenFactions(fac1, fac2);
                return rel == MyRelationsBetweenFactions.Friends;
            }

            return false;
        }
    }
}
