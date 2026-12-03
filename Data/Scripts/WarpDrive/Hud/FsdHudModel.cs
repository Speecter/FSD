using System;
using System.Globalization;
using Sandbox.Game.Entities;
using VRageMath;

namespace WarpDriveMod
{
    public enum HudDrive
    {
        None,
        Supercruise,
        Hyperspace,
        Capital
    }

    public enum HudPhase
    {
        Idle,
        Spool,
        SpoolDelayed,
        Hold,
        Charging,
        Countdown,
        Engaging,
        Transit,
        Exiting,
        Hyperdicted,
        Cruise,
        FleetHold
    }

    public static class HudFormat
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Distance(double meters)
        {
            if (meters < 1000.0)
                return ((int)meters).ToString(Inv) + " m";

            double km = meters / 1000.0;
            if (km < 100.0)
                return km.ToString("0.0", Inv) + "km";
            return ((long)km).ToString("N0", Inv) + "km";
        }

        public static string SecondsPrecise(float seconds)
        {
            if (seconds >= 60f)
                return Seconds(seconds);
            return seconds.ToString("0.00", Inv) + " s";
        }

        public static string Speed(double metersPerSecond)
        {
            if (metersPerSecond < 1000.0)
                return ((int)metersPerSecond).ToString(Inv) + " m/s";
            if (metersPerSecond < 10000.0)
                return (metersPerSecond / 1000.0).ToString("0.00", Inv) + "km/s";
            return (metersPerSecond / 1000.0).ToString("0.0", Inv) + "km/s";
        }

        public static string Seconds(float seconds)
        {
            if (seconds >= 60f)
                return ((int)(seconds / 60f)).ToString(Inv) + ":" + ((int)seconds % 60).ToString("00", Inv);
            return seconds.ToString("0.0", Inv) + " s";
        }

        public static string Percent(float fraction)
        {
            return ((int)(MathHelper.Clamp(fraction, 0f, 1f) * 100f + 0.5f)).ToString(Inv) + "%";
        }

        public static string Degrees(float degrees)
        {
            return degrees.ToString("0.0", Inv) + "°";
        }
    }

    public class FsdHudModel
    {
        public HudDrive Drive;
        public HudPhase Phase;
        public string DriveName = "";
        public bool Prototech;

        public bool HasProgress;
        public float Progress;
        public bool HasSeconds;
        public float SecondsLeft;
        public int CountdownDigit;

        public bool HasAlign;
        public Vector3D AlignLocal;
        public float AlignAngle;
        public float AlignTolerance = 5f;
        public float AlignBreak = 6.5f;
        public bool IsAligned { get { return HasAlign && AlignAngle <= AlignTolerance; } }

        public bool HasTarget;
        public string TargetName = "";
        public double TargetDistance;

        public double SpeedMps;

        public double ApparentSpeedKmps;

        public float HyperdictionIntensity;

        public float ShakeMagnitude;

        public float ShakeSeed;

        public float ArrivalRamp
        {
            get
            {
                return Phase == HudPhase.Transit && HasSeconds ? MathHelper.Clamp(1f - SecondsLeft / 5f, 0f, 1f) : 0f;
            }
        }

        private bool transitClockRunning;
        private DateTime transitClockStart;

        private readonly Random jitterRandom = new Random();
        private double apparentJitter = 1.0;
        private int jitterFrames;
        public bool InTransit;
        public float TravelProgress;

        public float SpeedFraction;
        public float GravityFactor;

        public bool HasCapacitor;
        public float CapFraction;
        public double RangeMeters;
        public double MaxRangeMeters;
        public string Note = "";

        public bool HasHeat;
        public float HeatFraction;
        public bool HasPower;
        public float PowerMW;

        public bool HasHyperdictor;
        public HyperdictorState HyperdictorState;
        public float HyperdictorCharge;
        public int HyperdictorStartupTicks;

        public bool BlindJump;

        public bool HasCruiseEta;

        public bool HasCruiseTrip;
        public float CruiseTripProgress;
        private Vector3D tripCoords;
        private double tripStartDistance;
        public float CruiseEtaSeconds;

        public int BrakeLevel;

        public bool HasGpsLock;
        public Vector3D GpsCoords;
        public string GpsName = "";

        public FleetJumpLobby Lobby;
        public bool IsFleetLeader;

        private double slowManualDistance;
        private float slowAltitudeProgress;
        private bool slowCapacitorLow;

        public string PhaseText()
        {
            switch (Phase)
            {
                case HudPhase.Spool: return "SPOOLING";
                case HudPhase.SpoolDelayed: return "SPOOL DELAYED - HOSTILES NEARBY";
                case HudPhase.Hold: return Drive == HudDrive.Capital ? "ALIGN TO TARGET" : "STANDBY - ALIGN TO TARGET";
                case HudPhase.Charging: return Drive == HudDrive.Capital && HasAlign && !IsAligned ? "CHARGING - ALIGN TO TARGET" : "CHARGING";
                case HudPhase.Countdown: return "ENGAGING";
                case HudPhase.Engaging: return "ENTERING HYPERSPACE";
                case HudPhase.Transit: return "IN HYPERSPACE";
                case HudPhase.Exiting: return "EXITING HYPERSPACE";
                case HudPhase.Hyperdicted: return "ERROR";
                case HudPhase.Cruise: return "SUPERCRUISE";
                case HudPhase.FleetHold: return IsFleetLeader ? "FLEET HOLD - FLEET JUMP TO ENGAGE" : "FLEET HOLD - AWAITING LEADER";
                default: return string.IsNullOrEmpty(Note) ? "READY" : Note;
            }
        }

        public bool Fill(MyCubeGrid grid, bool slow)
        {
            Drive = HudDrive.None;
            HasProgress = HasSeconds = HasAlign = HasTarget = InTransit = HasCapacitor = HasHeat = HasPower = HasHyperdictor = false;
            HasCruiseTrip = false;
            HyperdictionIntensity = 0f;
            ShakeMagnitude = 0f;
            HasCruiseEta = false;
            CruiseEtaSeconds = 0f;
            BrakeLevel = 0;
            Lobby = null;
            IsFleetLeader = BlindJump = HasGpsLock = false;
            Note = "";
            Progress = SecondsLeft = TravelProgress = 0f;
            TargetDistance = 0.0;
            CountdownDigit = 0;
            AlignTolerance = 5f;
            AlignBreak = 6.5f;

            var session = WarpDriveSession.instance;
            WarpSystem ws = session != null ? session.GetGridWarpSystem(grid) : null;
            if (ws == null)
            {
                transitClockRunning = false;
                return false;
            }

            HyperspaceSystem hs = ws.hyperspace;
            if (hs != null && (hs.hostDrive == null || !hs.hostDrive.supportsHyperspace))
                hs = null;
            CapitalFSD cap = ws.capitalFSD;

            Prototech = ws.isPrototech;

            if (cap != null && cap.state != CapitalFSD.CapState.idle)
                FillCapital(cap, grid, slow);
            else if (hs != null && hs.state != HyperspaceSystem.HyperState.idle)
                FillHyperspace(hs, grid, slow);
            else if (ws.warpState != WarpSystem.State.idle)
                FillSupercruise(ws, grid, slow);
            else if (hs != null)
                FillHyperspace(hs, grid, slow);
            else if (cap != null)
                FillCapital(cap, grid, slow);
            else
                FillSupercruise(ws, grid, slow);

            if (Drive == HudDrive.None)
            {
                transitClockRunning = false;
                return false;
            }

            UpdateTransitClock();

            if (Phase == HudPhase.Transit || Phase == HudPhase.Hyperdicted || Phase == HudPhase.Exiting || Phase == HudPhase.Engaging)
                HasGpsLock = false;

            DriveName = Drive == HudDrive.Capital ? "CAPITAL FSD" : Prototech ? "PROTOTECH FSD" : "FSD";

            if (ws.driveHeat > 0 || ws.warpState != WarpSystem.State.idle)
            {
                HasHeat = true;
                HeatFraction = MathHelper.Clamp(ws.driveHeat / 100f, 0f, 1f);
            }

            if (Drive == HudDrive.Supercruise && ws.warpState != WarpSystem.State.idle)
            {
                HasPower = true;
                PowerMW = ws.displayPowerMW;
            }

            var hd = HyperdictionSession.instance != null ? HyperdictionSession.instance.GetHyperdictorOnGrid(grid) : null;
            if (hd != null)
            {
                HasHyperdictor = true;
                HyperdictorState = hd.state;
                HyperdictorCharge = hd.storedChargeRatio;
                HyperdictorStartupTicks = hd.startupTicksLeft;
            }

            return true;
        }

        private void UpdateTransitClock()
        {
            if (Phase != HudPhase.Transit && Phase != HudPhase.Hyperdicted)
            {
                transitClockRunning = false;
                return;
            }

            if (!transitClockRunning)
            {
                transitClockRunning = true;
                transitClockStart = DateTime.UtcNow;
            }

            if (InTransit)
            {
                float t = MathHelper.Clamp((float)(DateTime.UtcNow - transitClockStart).TotalSeconds / 3f, 0f, 1f);
                ApparentSpeedKmps *= t * t * (3f - 2f * t);
            }
        }

        private void FillSupercruise(WarpSystem ws, MyCubeGrid grid, bool slow)
        {
            Drive = HudDrive.Supercruise;

            switch (ws.warpState)
            {
                case WarpSystem.State.charging:
                    Phase = ws.spoolDelayedByEnemy ? HudPhase.SpoolDelayed : HudPhase.Spool;
                    HasProgress = HasSeconds = true;
                    Progress = ws.spoolProgress;
                    SecondsLeft = ws.spoolSecondsLeft;
                    break;

                case WarpSystem.State.active:
                    Phase = HudPhase.Cruise;
                    SpeedMps = Math.Max(0.0, ws.currentSpeedPt * 60.0);

                    double t = ws.GetGravityInfluenceFactor();
                    if (slow)
                    {
                        double high = ws.GetCurrentHighDeckMps(t);
                        SpeedFraction = high > 1.0 ? (float)MathHelper.Clamp(SpeedMps / high, 0.0, 1.0) : 0f;
                        slowAltitudeProgress = (float)ws.AltitudeDropProgress();
                    }
                    GravityFactor = Math.Max((float)t, slowAltitudeProgress);
                    break;

                default:
                    Phase = HudPhase.Idle;
                    break;
            }

            if (Phase != HudPhase.Cruise)
                GravityFactor = SpeedFraction = slowAltitudeProgress = 0f;

            FillCruiseTarget(ws, grid);
        }

        private void FillCruiseTarget(WarpSystem ws, MyCubeGrid grid)
        {
            Vector3D coords;
            string name;
            if (!CruiseLock.TryGet(ws, out coords, out name))
                return;

            HasGpsLock = true;
            GpsCoords = coords;
            GpsName = string.IsNullOrEmpty(name) ? "GPS TARGET" : name;
            HasTarget = true;
            TargetName = GpsName;
            if (grid != null)
            {
                TargetDistance = Vector3D.Distance(coords, grid.PositionComp.GetPosition());

                if (Vector3D.DistanceSquared(coords, tripCoords) > 1.0 || TargetDistance > tripStartDistance)
                {
                    tripCoords = coords;
                    tripStartDistance = Math.Max(TargetDistance, 1.0);
                }
                HasCruiseTrip = true;
                CruiseTripProgress = (float)MathHelper.Clamp(1.0 - TargetDistance / tripStartDistance, 0.0, 1.0);
            }

            if (Phase != HudPhase.Cruise || SpeedMps <= 1.0 || grid == null)
                return;

            Vector3D toTarget = coords - grid.PositionComp.GetPosition();
            double targetLength = toTarget.Length();
            Vector3D heading = ws.CruiseDirection;
            if (heading.LengthSquared() < 0.5)
                heading = grid.WorldMatrix.Forward;
            double closingMps = targetLength > 1.0 ? SpeedMps * Vector3D.Dot(heading, toTarget / targetLength) : 0.0;
            if (closingMps <= 1.0)
                return;

            double remaining = Math.Max(0.0, TargetDistance - CruiseLock.ReachedMeters);
            HasCruiseEta = true;
            CruiseEtaSeconds = (float)(remaining / closingMps);

            if (closingMps > 1000.0 && CruiseEtaSeconds < 1.5f)
                BrakeLevel = 2;
            else if (closingMps > 1000.0 && CruiseEtaSeconds < 4f)
                BrakeLevel = 1;
        }

        private void FillHyperspace(HyperspaceSystem hs, MyCubeGrid grid, bool slow)
        {
            Drive = HudDrive.Hyperspace;
            AlignTolerance = HyperspaceSystem.alignmentToleranceDeg;
            AlignBreak = HyperspaceSystem.alignmentBreakDeg;

            bool gps = FillJumpTarget(hs);
            FillFleet(grid);

            if (slow)
            {
                SampleCapacitor(hs.hostDrive);
                slowManualDistance = hs.GetCurrentManualDistance();
            }
            HasCapacitor = true;

            switch (hs.state)
            {
                case HyperspaceSystem.HyperState.charging:
                    TargetDistance = hs.jumpDistance;
                    if (hs.isFleetHolding && hs.chargeProgress >= 1f)
                    {
                        Phase = HudPhase.FleetHold;
                    }
                    else
                    {
                        Phase = HudPhase.Charging;
                        HasProgress = HasSeconds = true;
                        Progress = hs.chargeProgress;
                        SecondsLeft = hs.chargeSecondsLeft;
                    }
                    FillHyperspaceAlign(hs, gps);
                    break;

                case HyperspaceSystem.HyperState.holdingCharge:
                    Phase = HudPhase.Hold;
                    TargetDistance = hs.jumpDistance;
                    FillHyperspaceAlign(hs, gps);
                    break;

                case HyperspaceSystem.HyperState.countdown:
                    Phase = HudPhase.Countdown;
                    HasProgress = HasSeconds = true;
                    Progress = hs.countdownProgress;
                    SecondsLeft = hs.countdownSecondsLeft;
                    CountdownDigit = Math.Max(1, (int)Math.Ceiling(SecondsLeft));
                    TargetDistance = hs.jumpDistance;
                    FillHyperspaceAlign(hs, gps);
                    break;

                case HyperspaceSystem.HyperState.active:
                    if (!FillHyperdicted(hs.hyperdiction, hs.JumpDestination, hs.jumpDistance, hs.gridSystem?.mainGrid, hs.transitShakeMagnitude, 0.3f))
                        FillTransit(hs.transitDistanceProgress, hs.transitSecondsLeft, hs.currentTransitSpeed, hs.jumpDistance);
                    break;

                default:
                    Phase = HudPhase.Idle;
                    if (gps && hs.SelectedGpsCoords.HasValue && grid != null)
                        TargetDistance = Vector3D.Distance(hs.SelectedGpsCoords.Value, grid.PositionComp.GetPosition());
                    else
                        TargetDistance = slowManualDistance;

                    if (slowCapacitorLow)
                        Note = "CAPACITOR CHARGING";
                    break;
            }
        }

        private void SampleCapacitor(WarpDrive drive)
        {
            RangeMeters = drive?.ChargedRange() ?? 0.0;
            MaxRangeMeters = drive?.MaxJumpRange() ?? 0.0;
            double capacity = drive?.StoreCapacityMWh() ?? 0.0;
            CapFraction = capacity > 0.0001 ? (float)MathHelper.Clamp((drive?.capStoredMWh ?? 0f) / capacity, 0.0, 1.0) : 0f;
            slowCapacitorLow = RangeMeters < HyperspaceSystem.minJumpDistance;
        }

        private bool FillJumpTarget(IJumpDrive drive)
        {
            bool gps = drive.mode == HyperspaceSystem.JumpMode.gpsWaypoint;
            if (gps && !string.IsNullOrEmpty(drive.selectedGpsName))
            {
                HasTarget = true;
                TargetName = drive.selectedGpsName;
            }
            else if (!gps)
            {
                HasTarget = true;
                TargetName = "BLIND";
            }

            if (gps && drive.SelectedGpsCoords.HasValue)
            {
                HasGpsLock = true;
                GpsCoords = drive.SelectedGpsCoords.Value;
                GpsName = string.IsNullOrEmpty(drive.selectedGpsName) ? "GPS TARGET" : drive.selectedGpsName;
            }
            return gps;
        }

        private void FillHyperspaceAlign(HyperspaceSystem hs, bool gps)
        {
            if (!gps && !hs.isFleetJump)
            {
                BlindJump = true;
                return;
            }

            Vector3D dir;
            var cockpit = hs.gridSystem?.LocalSeat();
            if (cockpit != null && hs.TryGetAlignTarget(cockpit, out dir))
                SetAlign(dir, cockpit.WorldMatrix);
        }

        private void FillFleet(MyCubeGrid grid)
        {
            if (grid == null)
                return;

            FleetJumpLobby lobby = FleetJumpSystem.GetLobbyForGrid(grid.EntityId);
            if (lobby == null || lobby.isExecuting)
                return;

            Lobby = lobby;
            IsFleetLeader = lobby.leaderGridId == grid.EntityId;
        }

        private void FillCapital(CapitalFSD cap, MyCubeGrid grid, bool slow)
        {
            Drive = HudDrive.Capital;
            AlignTolerance = CapitalFSD.alignmentToleranceDeg;
            AlignBreak = CapitalFSD.alignmentBreakDeg;

            bool gps = FillJumpTarget(cap);
            FillFleet(grid);

            if (slow)
            {
                SampleCapacitor(cap.hostDrive);
                slowManualDistance = cap.GetCurrentManualDistance();
            }
            HasCapacitor = true;

            switch (cap.state)
            {
                case CapitalFSD.CapState.holdingCharge:
                    Phase = HudPhase.Hold;
                    TargetDistance = cap.jumpDistance;
                    FillCapitalAlign(cap, gps);
                    break;

                case CapitalFSD.CapState.charging:
                    if (cap.isFleetHolding && cap.fleetChargeDone)
                    {
                        Phase = HudPhase.FleetHold;
                    }
                    else
                    {
                        Phase = HudPhase.Charging;
                        HasProgress = HasSeconds = true;
                        Progress = cap.stateProgress;
                        SecondsLeft = cap.stateSecondsLeft;
                    }
                    TargetDistance = cap.jumpDistance;
                    FillCapitalAlign(cap, gps);
                    break;

                case CapitalFSD.CapState.engageRiser:
                case CapitalFSD.CapState.jumpIn:
                    Phase = HudPhase.Engaging;
                    HasProgress = HasSeconds = true;
                    Progress = cap.stateProgress;
                    SecondsLeft = cap.stateSecondsLeft;
                    TargetDistance = cap.jumpDistance;
                    break;

                case CapitalFSD.CapState.transit:
                    if (!FillHyperdicted(cap.hyperdiction, cap.JumpDestination, cap.jumpDistance, cap.gridSystem?.mainGrid, cap.transitShakeMagnitude, 0.7f))
                        FillTransit(cap.transitDistanceProgress, cap.stateSecondsLeft, cap.currentTransitSpeed, cap.jumpDistance);
                    break;

                case CapitalFSD.CapState.jumpOut:
                    Phase = HudPhase.Exiting;
                    HasProgress = HasSeconds = true;
                    Progress = cap.stateProgress;
                    SecondsLeft = cap.stateSecondsLeft;
                    break;

                default:
                    Phase = HudPhase.Idle;
                    if (gps && cap.SelectedGpsCoords.HasValue && grid != null)
                        TargetDistance = Vector3D.Distance(cap.SelectedGpsCoords.Value, grid.PositionComp.GetPosition());
                    else
                        TargetDistance = slowManualDistance;

                    if (slowCapacitorLow)
                        Note = "CAPACITOR CHARGING";
                    break;
            }
        }

        private void FillCapitalAlign(CapitalFSD cap, bool gps)
        {
            if (!gps && !cap.isFleetJump)
            {
                BlindJump = true;
                return;
            }

            Vector3D dir;
            var cockpit = cap.gridSystem?.LocalSeat();
            if (cockpit != null && cap.TryGetAlignTarget(cockpit, out dir))
                SetAlign(dir, cockpit.WorldMatrix);
        }

        private bool FillHyperdicted(HyperdictionSequence seq, Vector3D destination, double jumpDistance, MyCubeGrid grid, float shake, float shakeSeed)
        {
            ShakeMagnitude = shake;
            ShakeSeed = shakeSeed;
            if (seq == null)
                return false;

            HyperdictionIntensity = MathHelper.Clamp((seq.ShakeAt(seq.elapsedTicks) - 1f) / 0.6f, 0f, 1f);
            if (seq.isRecovering)
                return false;

            Phase = HudPhase.Hyperdicted;
            HasProgress = true;

            Vector3D here, next, tangent;
            seq.PathAt(seq.elapsedTicks, out here, out tangent);
            seq.PathAt(seq.elapsedTicks + 1, out next, out tangent);

            InTransit = true;
            SpeedMps = Vector3D.Distance(here, next) * 60.0;
            UpdateApparentSpeed();

            Vector3D position = grid != null ? grid.PositionComp.WorldAABB.Center : here;
            TargetDistance = Vector3D.Distance(position, destination);
            TravelProgress = jumpDistance > 1.0 ? (float)MathHelper.Clamp(1.0 - TargetDistance / jumpDistance, 0.0, 1.0) : 0f;
            Progress = TravelProgress;

            HasSeconds = true;
            SecondsLeft = SpeedMps > 1.0 ? (float)Math.Min(TargetDistance / SpeedMps, 9999.0) : 9999f;
            return true;
        }

        private void FillTransit(float progress, float secondsLeft, double speedKmps, double jumpDistance)
        {
            Phase = HudPhase.Transit;
            InTransit = true;
            TravelProgress = progress;
            HasProgress = HasSeconds = true;
            Progress = TravelProgress;
            SecondsLeft = secondsLeft;
            SpeedMps = speedKmps * 1000.0;
            UpdateApparentSpeed();
            TargetDistance = Math.Max(0.0, jumpDistance * (1.0 - TravelProgress));
        }

        private void UpdateApparentSpeed()
        {
            if (++jitterFrames >= 4)
            {
                jitterFrames = 0;
                apparentJitter = 1.0 + 0.012 * (jitterRandom.NextDouble() * 2.0 - 1.0);
            }
            ApparentSpeedKmps = SpeedMps / 1000.0 * 420.0 * apparentJitter;
        }

        private void SetAlign(Vector3D dir, MatrixD cockpit)
        {
            HasAlign = true;
            AlignAngle = (float)MathHelper.ToDegrees(Math.Acos(MathHelper.Clamp(Vector3D.Dot((Vector3D)cockpit.Forward, dir), -1.0, 1.0)));
            AlignLocal = Vector3D.TransformNormal(dir, MatrixD.Transpose(cockpit));
        }
    }
}
