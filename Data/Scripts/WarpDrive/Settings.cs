using System;
using System.Collections.Generic;
using System.IO;
using ProtoBuf;
using Sandbox.ModAPI;
using VRageMath;

namespace WarpDriveMod
{
    [ProtoContract]
    public class Settings
    {
        public static Settings instance;
        
        public const string filename = "FSDriveConfig.cfg";

        [ProtoMember(1)]
        public double maxSpeed;

        [ProtoMember(2)]
        public double startSpeed;

        [ProtoMember(3)]
        public float maxHeat;

        [ProtoMember(4)]
        public float heatGain;

        [ProtoMember(5)]
        public float heatDissipationDrive;

        [ProtoMember(11)]
        public bool AllowInGravity;

        [ProtoMember(13)]
        public bool AllowToDetectEnemyGrids;

        [ProtoMember(14)]
        public double DetectEnemyGridInRange;

        [ProtoMember(15)]
        public double DelayJumpIfEnemyIsNear;

        [ProtoMember(16)]
        public double DelayJump;

        [ProtoMember(25)]
        public float GravitySpeedMultiplier;

        [ProtoMember(19)]
        public float MinAltitudeMultiplier;

        [ProtoMember(26)]
        public float MaxGravityMultiplier;

        [ProtoMember(21)]
        public double PrototechJump;

        [ProtoMember(22)]
        public float HeatSinkDissipation; 

        [ProtoMember(23)]
        public float HeatSinkCapacityBonus;

        [ProtoMember(24)]
        public bool AllowInSafeZone;

        [ProtoMember(27)]
        public float DrivePowerMultiplier;

        public static Settings GetDefaults()
        {
            return new Settings
            {
                maxSpeed = 50000.0 / 60d, //Maximum supercruise speed, in km/s. Default is 50km/s.
                startSpeed = 1000.0 / 60d, //Initial cruise speed in km/s. Allows up to maxSpeed. Default is 1km/s.
                maxHeat = 1.0f, //Multiplier for FSD heat capacities. Does not affect Heat Sinks. Default is 1.
                heatGain = 1.0f, //Multiplier for global heat generation. Set to 0 to disable heat entirely. Default is 1.
                heatDissipationDrive = 2.0f / 60f, //Heat/sec FSD dissipation rate. Does not affect Heat Sink dissipation. SG is 1/5 of this. This value is 10x ingame. Default is 2.
                AllowInGravity = true, //Allows FSD use in gravity. If true, the ship slows down near planets (see "GravitySpeedMultiplier") and drops out at "MaxGravityMultiplier" or below the drop altitude (see "MinAltitudeMultiplier"). Default is true.
                AllowToDetectEnemyGrids = false, //If true, spooling time is delayed to "DelayJumpIfEnemyIsNear" when an enemy is within "DetectEnemyGridInRange". Default is false.
                DetectEnemyGridInRange = 2000.0, //Detection range in meters for enemy grids if "AllowToDetectEnemyGrids=true". Default is 2000m.
                DelayJumpIfEnemyIsNear = 30.0, //Spooling time for all drives when an enemy is within "DetectEnemyGridInRange". Max 90s, min is "DelayJump". Default is 30s.
                DelayJump = 10.0, //Spooling time for standard drives. Max 90s, min 3s. Default is 10s.
                PrototechJump = 5.0, //Spooling time for Prototech drives. Max 90s, min 3s. Default is 5s.
                GravitySpeedMultiplier = 1.0f, //Scales how slow supercruise gets near planets. A multiplier of 1 keeps the normal slowdown; lower values make ships slower in gravity. Default and maximum are 1.
                MinAltitudeMultiplier = 1.0f, //Multiplier for minimum allowed supercruise altitude on planets. Accepted range is 0.1 to 10. Default is 1.
                MaxGravityMultiplier = 0.9f, //Multiplier of planet surface gravity reached before dropping out of supercruise. Accepted range is 0.0 to 0.9, meaning up to 90% gravity. Default is 0.9.
                HeatSinkDissipation = 1.5f / 60f, //Heat/sec Heat Sink dissipation rate. Does not affect FSD dissipation. SG is 1/5 of this. This value is 10x ingame. Default is 1.5.
                HeatSinkCapacityBonus = 80.0f, //Flat heat capacity added per active vent. SG is 1/5 of this. This value is 10x ingame. Default is 80.
                AllowInSafeZone = false, //Allows drives to spool and operate inside safe zones. Warning: enabling this can allow for economy station theft. Default is false.
                DrivePowerMultiplier = 1.0f //Multiplier on all drive power usage rates. Default is 1.
            };
        }

        public static Settings GetShared()
        {
            if (instance == null)
            {
                instance = (MyAPIGateway.Utilities.IsDedicated || MyAPIGateway.Multiplayer.IsServer) ? Load() : GetDefaults();
                HeatSink.heatEnabled = instance.heatGain > 0f;
            }
            return instance;
        }

        public void CopyFrom(Settings m)
        {
            maxSpeed = m.maxSpeed;
            startSpeed = m.startSpeed;
            maxHeat = m.maxHeat;
            heatGain = m.heatGain;
            HeatSink.heatEnabled = heatGain > 0f;
            heatDissipationDrive = m.heatDissipationDrive;
            AllowInGravity = m.AllowInGravity;
            AllowToDetectEnemyGrids = m.AllowToDetectEnemyGrids;
            DetectEnemyGridInRange = m.DetectEnemyGridInRange;
            DelayJumpIfEnemyIsNear = m.DelayJumpIfEnemyIsNear;
            DelayJump = m.DelayJump;
            PrototechJump = m.PrototechJump;
            GravitySpeedMultiplier = m.GravitySpeedMultiplier;
            MinAltitudeMultiplier = m.MinAltitudeMultiplier;
            MaxGravityMultiplier = m.MaxGravityMultiplier;
            HeatSinkDissipation = m.HeatSinkDissipation;
            HeatSinkCapacityBonus = m.HeatSinkCapacityBonus;
            DrivePowerMultiplier = m.DrivePowerMultiplier;
            AllowInSafeZone = m.AllowInSafeZone;
        }

        public static Settings Load()
        {
            Settings configDefault = GetConfigDefault();
            Settings settings;
            bool save;

            try
            {
                if (MyAPIGateway.Utilities.FileExistsInWorldStorage(filename, typeof(Settings)))
                {
                    TextReader reader = MyAPIGateway.Utilities.ReadFileInWorldStorage(filename, typeof(Settings));
                    string text = reader.ReadToEnd();
                    reader.Close();

                    settings = MyAPIGateway.Utilities.SerializeFromXML<Settings>(text);
                    save = HealConfigFile(text, settings, configDefault);
					}
                    else
					{
                    settings = GetConfigDefault();
                    save = true;
                }

                if (Validate(settings, configDefault))
                    save = true;
            }
            catch (Exception)
            {
                settings = GetConfigDefault();
                save = true;
            }

            if (save)
                Save(settings);

            settings.maxSpeed = settings.maxSpeed * 1000 / 60d;
            settings.startSpeed = settings.startSpeed * 1000 / 60d;
            settings.heatDissipationDrive /= 60f;
            settings.HeatSinkDissipation /= 60f;

            return settings;
        }

        private static Settings GetConfigDefault()
        {
            Settings settings = GetDefaults();
            settings.maxSpeed = settings.maxSpeed * 60d / 1000;
            settings.startSpeed = settings.startSpeed * 60d / 1000;
            settings.heatDissipationDrive *= 60f;
            settings.HeatSinkDissipation *= 60f;
            return settings;
        }

        private static bool Validate(Settings saved, Settings defaults)
        {
            bool changed = false;

            if (!(saved.maxSpeed > 0))
            {
                saved.maxSpeed = defaults.maxSpeed;
                changed = true;
            }

            if (!(saved.startSpeed > 0) || saved.startSpeed > saved.maxSpeed)
            {
                saved.startSpeed = Math.Min(defaults.startSpeed, saved.maxSpeed);
                changed = true;
            }

            if (!(saved.maxHeat > 0f && saved.maxHeat <= 200f))
            {
                saved.maxHeat = defaults.maxHeat;
                changed = true;
            }

            if (saved.heatDissipationDrive < 0f)
            {
                saved.heatDissipationDrive = 0f;
                changed = true;
        }

            if (!(saved.HeatSinkDissipation > 0f))
            {
                saved.HeatSinkDissipation = defaults.HeatSinkDissipation;
                changed = true;
            }

            if (!(saved.HeatSinkCapacityBonus > 0f))
            {
                saved.HeatSinkCapacityBonus = defaults.HeatSinkCapacityBonus;
                changed = true;
            }

            if (!(saved.DrivePowerMultiplier >= 0f))
            {
                saved.DrivePowerMultiplier = defaults.DrivePowerMultiplier;
                changed = true;
            }

            if (!(saved.DelayJump >= 3 && saved.DelayJump <= 90))
            {
                saved.DelayJump = defaults.DelayJump;
                changed = true;
            }

            if (!(saved.PrototechJump >= 3 && saved.PrototechJump <= 90))
            {
                saved.PrototechJump = defaults.PrototechJump;
                changed = true;
            }

            if (!(saved.DelayJumpIfEnemyIsNear <= 90))
            {
                saved.DelayJumpIfEnemyIsNear = defaults.DelayJumpIfEnemyIsNear;
                changed = true;
            }

            double minEnemyDelay = Math.Max(saved.DelayJump, saved.PrototechJump);
            if (saved.DelayJumpIfEnemyIsNear < minEnemyDelay)
            {
                saved.DelayJumpIfEnemyIsNear = minEnemyDelay;
                changed = true;
            }

            if (!(saved.DetectEnemyGridInRange > 0))
            {
                saved.DetectEnemyGridInRange = defaults.DetectEnemyGridInRange;
                changed = true;
            }

            if (float.IsNaN(saved.GravitySpeedMultiplier) || saved.GravitySpeedMultiplier < 0.1f || saved.GravitySpeedMultiplier > 1.0f)
            {
                if (float.IsNaN(saved.GravitySpeedMultiplier) || saved.GravitySpeedMultiplier <= 0f)
                    saved.GravitySpeedMultiplier = defaults.GravitySpeedMultiplier;
                else
                    saved.GravitySpeedMultiplier = MathHelper.Clamp(saved.GravitySpeedMultiplier, 0.1f, 1.0f);
                changed = true;
            }

            if (float.IsNaN(saved.MinAltitudeMultiplier) || saved.MinAltitudeMultiplier < 0.1f || saved.MinAltitudeMultiplier > 10f)
            {
                if (float.IsNaN(saved.MinAltitudeMultiplier) || saved.MinAltitudeMultiplier <= 0f)
                    saved.MinAltitudeMultiplier = defaults.MinAltitudeMultiplier;
                else
                    saved.MinAltitudeMultiplier = MathHelper.Clamp(saved.MinAltitudeMultiplier, 0.1f, 10f);
                changed = true;
            }

            if (float.IsNaN(saved.MaxGravityMultiplier) || saved.MaxGravityMultiplier < 0.0f || saved.MaxGravityMultiplier > 0.9f)
            {
                if (float.IsNaN(saved.MaxGravityMultiplier))
                    saved.MaxGravityMultiplier = defaults.MaxGravityMultiplier;
                else
                    saved.MaxGravityMultiplier = MathHelper.Clamp(saved.MaxGravityMultiplier, 0.0f, 0.9f);
                changed = true;
            }

            return changed;
        }

        private static bool HealConfigFile(string xml, Settings saved, Settings defaults)
        {
            bool healed = false;
            Func<string, bool> missing = name => xml == null || !xml.Contains("<" + name + ">");

            if (missing("maxSpeed")) { saved.maxSpeed = defaults.maxSpeed; healed = true; }
            if (missing("startSpeed")) { saved.startSpeed = defaults.startSpeed; healed = true; }
            if (missing("maxHeat")) { saved.maxHeat = defaults.maxHeat; healed = true; }
            if (missing("heatGain")) { saved.heatGain = defaults.heatGain; healed = true; }
            if (missing("heatDissipationDrive")) { saved.heatDissipationDrive = defaults.heatDissipationDrive; healed = true; }
            if (missing("AllowInGravity")) { saved.AllowInGravity = defaults.AllowInGravity; healed = true; }
            if (missing("AllowToDetectEnemyGrids")) { saved.AllowToDetectEnemyGrids = defaults.AllowToDetectEnemyGrids; healed = true; }
            if (missing("DetectEnemyGridInRange")) { saved.DetectEnemyGridInRange = defaults.DetectEnemyGridInRange; healed = true; }
            if (missing("DelayJumpIfEnemyIsNear")) { saved.DelayJumpIfEnemyIsNear = defaults.DelayJumpIfEnemyIsNear; healed = true; }
            if (missing("DelayJump")) { saved.DelayJump = defaults.DelayJump; healed = true; }
            if (missing("GravitySpeedMultiplier")) { saved.GravitySpeedMultiplier = defaults.GravitySpeedMultiplier; healed = true; }
            if (missing("MinAltitudeMultiplier")) { saved.MinAltitudeMultiplier = defaults.MinAltitudeMultiplier; healed = true; }
            if (missing("MaxGravityMultiplier")) { saved.MaxGravityMultiplier = defaults.MaxGravityMultiplier; healed = true; }
            if (missing("PrototechJump")) { saved.PrototechJump = defaults.PrototechJump; healed = true; }
            if (missing("HeatSinkDissipation")) { saved.HeatSinkDissipation = defaults.HeatSinkDissipation; healed = true; }
            if (missing("HeatSinkCapacityBonus")) { saved.HeatSinkCapacityBonus = defaults.HeatSinkCapacityBonus; healed = true; }
            if (missing("AllowInSafeZone")) { saved.AllowInSafeZone = defaults.AllowInSafeZone; healed = true; }
            if (missing("DrivePowerMultiplier")) { saved.DrivePowerMultiplier = defaults.DrivePowerMultiplier; healed = true; }

            return healed;
        }

        private static readonly Dictionary<string, string> configComments = new Dictionary<string, string>
        {
            { "maxSpeed", "Maximum supercruise speed, in km/s. Default is 50km/s." },
            { "startSpeed", "Initial cruise speed in km/s. Allows up to maxSpeed. Default is 1km/s." },
            { "maxHeat", "Multiplier for FSD heat capacities. Does not affect Heat Sinks. Default is 1." },
            { "heatGain", "Multiplier for global heat generation. Set to 0 to disable heat entirely. Default is 1." },
            { "heatDissipationDrive", "Heat/sec FSD dissipation rate. Does not affect Heat Sink dissipation. SG is 1/5 of this. This value is 10x ingame. Default is 2." },
            { "AllowInGravity", "Allows FSD use in gravity. If true, the ship slows down near planets (see \"GravitySpeedMultiplier\") and drops out at \"MaxGravityMultiplier\" or below the drop altitude (see \"MinAltitudeMultiplier\"). Default is true." },
            { "AllowToDetectEnemyGrids", "If true, spooling time is delayed to \"DelayJumpIfEnemyIsNear\" when an enemy is within \"DetectEnemyGridInRange\". Default is false." },
            { "DetectEnemyGridInRange", "Detection range in meters for enemy grids if \"AllowToDetectEnemyGrids=true\". Default is 2000m." },
            { "DelayJumpIfEnemyIsNear", "Spooling time for all drives when an enemy is within \"DetectEnemyGridInRange\". Max 90s, min is \"DelayJump\". Default is 30s." },
            { "DelayJump", "Spooling time for standard drives. Max 90s, min 3s. Default is 10s." },
            { "PrototechJump", "Spooling time for Prototech drives. Max 90s, min 3s. Default is 5s." },
            { "GravitySpeedMultiplier", "Scales how slow supercruise gets near planets. A multiplier of 1 keeps the normal slowdown; lower values make ships slower in gravity. Default and maximum are 1." },
            { "MinAltitudeMultiplier", "Multiplier for minimum allowed supercruise altitude on planets. Accepted range is 0.1 to 10. Default is 1." },
            { "MaxGravityMultiplier", "Multiplier of planet surface gravity reached before dropping out of supercruise. Accepted range is 0.0 to 0.9, meaning up to 90% gravity. Default is 0.9." },
            { "HeatSinkDissipation", "Heat/sec Heat Sink dissipation rate. Does not affect FSD dissipation. SG is 1/5 of this. This value is 10x ingame. Default is 1.5." },
            { "HeatSinkCapacityBonus", "Flat heat capacity added per active vent. SG is 1/5 of this. This value is 10x ingame. Default is 80." },
            { "AllowInSafeZone", "Allows drives to spool and operate inside safe zones. Warning: enabling this can allow for economy station theft. Default is false." },
            { "DrivePowerMultiplier", "Multiplier on all drive power usage rates. Default is 1." },
        };

        private static string WriteConfigComments(string xml)
        {
            foreach (KeyValuePair<string, string> comment in configComments)
            {
                int tag = xml.IndexOf("<" + comment.Key + ">", StringComparison.Ordinal);
                if (tag < 0)
                    continue;

                int lineStart = xml.LastIndexOf('\n', tag) + 1;
                string indent = xml.Substring(lineStart, tag - lineStart);

                if (indent.Trim().Length == 0)
                    xml = xml.Insert(lineStart, indent + "<!-- " + comment.Value + " -->" + Environment.NewLine);
                else
                    xml = xml.Insert(tag, "<!-- " + comment.Value + " -->");
            }

            return xml;
        }

        public static void Save(Settings settings)
        {
            try
            {
                TextWriter writer = MyAPIGateway.Utilities.WriteFileInWorldStorage(filename, typeof(Settings));
                writer.Write(WriteConfigComments(MyAPIGateway.Utilities.SerializeToXML(settings)));
                writer.Close();
            }
            catch (Exception)
            {
            }
        }
    }
}
