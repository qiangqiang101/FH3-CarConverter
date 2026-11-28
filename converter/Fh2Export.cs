// Exports Forza Horizon 2 cars from FH2's game database into the FH2 add-on format Extra Options reads:
// database.json (the cars' rows and everything they reference that FH3 lacks) and strings.json (their
// names from FH2's string tables, per language). C# port of fh2_to_fh3_cars.py.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

static class Fh2Export
{
    // Tables of a car and the column naming the car, in the order FH2 add-on packs use.
    static readonly (string table, string column)[] CarTables =
    {
        ("Data_Car", "Id"), ("CameraOverrides", "CarId"), ("CarPartPositions", "Ordinal"), ("Combo_Colors", "Ordinal"),
        ("Data_Car_Buckets", "CarId"), ("List_AntiSwayPhysics", "Ordinal"), ("List_SpringDamperPhysics", "Ordinal"),
        ("List_UpgradeAntiSwayFront", "Ordinal"), ("List_UpgradeAntiSwayRear", "Ordinal"), ("List_UpgradeBrakes", "Ordinal"),
        ("List_UpgradeCarBody", "Ordinal"), ("List_UpgradeDrivetrain", "Ordinal"), ("List_UpgradeEngine", "Ordinal"),
        ("List_UpgradeMotor", "Ordinal"), ("List_UpgradeRearWing", "Ordinal"), ("List_UpgradeRimSizeFront", "Ordinal"),
        ("List_UpgradeRimSizeRear", "Ordinal"), ("List_UpgradeSpringDamper", "Ordinal"), ("List_UpgradeTireCompound", "Ordinal"),
    };
    // Rows referenced through an id column; rows whose key FH3 already has are not exported (ids are stable).
    static readonly Dictionary<string, (string table, string key)> References = new()
    {
        ["CarBodyId"] = ("Data_CarBody", "Id"), ["CarBodyID"] = ("Data_CarBody", "Id"),
        ["EngineID"] = ("Data_Engine", "EngineID"), ["EngineId"] = ("Data_Engine", "EngineID"),
        ["DrivetrainID"] = ("Data_Drivetrain", "DrivetrainID"), ["DrivetrainId"] = ("Data_Drivetrain", "DrivetrainID"),
        ["MotorID"] = ("Data_Motor", "MotorID"),
        ["TorqueCurveID"] = ("List_TorqueCurve", "TorqueCurveID"), ["AeroPhysicsID"] = ("List_AeroPhysics", "AeroPhysicsID"),
        ["AntiSwayPhysicsID"] = ("List_AntiSwayPhysics", "AntiSwayPhysicsID"),
        ["SpringDamperPhysicsID"] = ("List_SpringDamperPhysics", "SpringDamperPhysicsID"),
        ["StockWheelID"] = ("List_Wheels", "ID"), ["MakeID"] = ("List_CarMake", "ID"),
    };
    // Upgrade tables hanging off an engine, body, drivetrain or motor: (table, column, parent table).
    static readonly (string table, string column, string parent)[] ChildTables =
    {
        ("List_UpgradeCarBodyChassisStiffness", "CarBodyId", "Data_CarBody"), ("List_UpgradeCarBodyFrontBumper", "CarBodyId", "Data_CarBody"),
        ("List_UpgradeCarBodyHood", "CarBodyID", "Data_CarBody"), ("List_UpgradeCarBodyRearBumper", "CarBodyId", "Data_CarBody"),
        ("List_UpgradeCarBodySideSkirt", "CarBodyID", "Data_CarBody"), ("List_UpgradeCarBodyTireWidthFront", "CarBodyId", "Data_CarBody"),
        ("List_UpgradeCarBodyTireWidthRear", "CarBodyId", "Data_CarBody"), ("List_UpgradeCarBodyWeight", "CarBodyId", "Data_CarBody"),
        ("List_UpgradeDrivetrainClutch", "DrivetrainID", "Data_Drivetrain"), ("List_UpgradeDrivetrainDifferential", "DrivetrainID", "Data_Drivetrain"),
        ("List_UpgradeDrivetrainDriveline", "DrivetrainId", "Data_Drivetrain"), ("List_UpgradeDrivetrainTransmission", "DrivetrainID", "Data_Drivetrain"),
        ("List_UpgradeEngineCamshaft", "EngineID", "Data_Engine"), ("List_UpgradeEngineDisplacement", "EngineID", "Data_Engine"),
        ("List_UpgradeEngineExhaust", "EngineID", "Data_Engine"), ("List_UpgradeEngineFlywheel", "EngineID", "Data_Engine"),
        ("List_UpgradeEngineFuelSystem", "EngineID", "Data_Engine"), ("List_UpgradeEngineIgnition", "EngineID", "Data_Engine"),
        ("List_UpgradeEngineIntake", "EngineID", "Data_Engine"), ("List_UpgradeEngineIntercooler", "EngineID", "Data_Engine"),
        ("List_UpgradeEngineManifold", "EngineID", "Data_Engine"), ("List_UpgradeEngineOilCooling", "EngineID", "Data_Engine"),
        ("List_UpgradeEnginePistonsCompression", "EngineID", "Data_Engine"), ("List_UpgradeEngineTurboSingle", "EngineID", "Data_Engine"),
        ("List_UpgradeEngineTurboTwin", "EngineID", "Data_Engine"), ("List_UpgradeEngineValves", "EngineID", "Data_Engine"),
        ("List_UpgradeMotorParts", "MotorID", "Data_Motor"),
    };
    static readonly Dictionary<string, string> StringTables = new() { ["Data_Car"] = "Data_Car.str", ["List_CarMake"] = "List_CarMake.str" };

    class Db : IDisposable
    {
        public readonly SqliteConnection Connection;
        readonly Dictionary<string, List<string>> columns = new();
        public Db(string root)
        {
            string path = Path.Combine(root, "media", "stripped", "gamedbRC.slt");
            if (!File.Exists(path)) throw new FileNotFoundException("game database not found", path);
            Connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
            Connection.Open();
        }
        public List<string> Columns(string table)
        {
            if (columns.TryGetValue(table, out var c)) return c;
            c = new List<string>();
            using var cmd = Connection.CreateCommand();
            cmd.CommandText = "pragma table_info(\"" + table + "\")";
            using var r = cmd.ExecuteReader();
            while (r.Read()) c.Add(r.GetString(1));
            return columns[table] = c;
        }
        public string Key(string table)
        {
            using var cmd = Connection.CreateCommand();
            cmd.CommandText = "pragma table_info(\"" + table + "\")";
            using var r = cmd.ExecuteReader();
            string first = null;
            while (r.Read()) { first ??= r.GetString(1); if (r.GetInt32(5) != 0) return r.GetString(1); }
            return first ?? "Id";
        }
        public List<Dictionary<string, object>> Rows(string table, string column, object value)
        {
            var cols = Columns(table);
            var list = new List<Dictionary<string, object>>();
            if (!cols.Contains(column)) return list;
            using var cmd = Connection.CreateCommand();
            cmd.CommandText = "select * from \"" + table + "\" where \"" + column + "\"=$v";
            cmd.Parameters.AddWithValue("$v", value);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var row = new Dictionary<string, object>();
                for (int i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                list.Add(row);
            }
            return list;
        }
        public bool Exists(string table, string key, object value)
        {
            try
            {
                using var cmd = Connection.CreateCommand();
                cmd.CommandText = "select 1 from \"" + table + "\" where \"" + key + "\"=$v limit 1";
                cmd.Parameters.AddWithValue("$v", value);
                return cmd.ExecuteScalar() != null;
            }
            catch (SqliteException) { return false; }
        }
        public void Dispose() => Connection.Dispose();
    }

    static void ExportCar(Db fh2, Db fh3, long carId, Dictionary<string, Dictionary<string, Dictionary<string, object>>> tables, Dictionary<string, string> keys)
    {
        void Add(string table, Dictionary<string, object> row)
        {
            if (!keys.ContainsKey(table)) keys[table] = fh2.Key(table);
            if (!tables.TryGetValue(table, out var rows)) tables[table] = rows = new Dictionary<string, Dictionary<string, object>>();
            rows[Convert.ToString(row[keys[table]])] = row;
        }
        var pending = new Stack<(string table, Dictionary<string, object> row)>();
        foreach (var (table, column) in CarTables)
            foreach (var row in fh2.Rows(table, column, carId)) { Add(table, row); pending.Push((table, row)); }
        var seen = new HashSet<string>();
        while (pending.Count > 0)
        {
            var (_, row) = pending.Pop();
            foreach (var (column, (refTable, refKey)) in References)
            {
                if (!row.TryGetValue(column, out var value) || value == null) continue;
                long id = Convert.ToInt64(value);
                if (id <= 0 || !seen.Add(refTable + ":" + id)) continue;
                if (fh3.Exists(refTable, refKey, id)) continue;
                foreach (var refRow in fh2.Rows(refTable, refKey, id))
                {
                    Add(refTable, refRow); pending.Push((refTable, refRow));
                    foreach (var (child, childColumn, parent) in ChildTables)
                    {
                        if (parent != refTable) continue;
                        foreach (var childRow in fh2.Rows(child, childColumn, id)) { Add(child, childRow); pending.Push((child, childRow)); }
                    }
                }
            }
        }
    }

    // FH2 "LSB2" string table: section 0 holds count+1 entries (u16 key, u32 offset in UTF-16 units; the
    // last entry is a sentinel) followed by a pool of NUL-terminated UTF-16 strings.
    static Dictionary<int, string> ReadStringTable(byte[] data)
    {
        int section = BitConverter.ToInt32(data, 20);
        int count = BitConverter.ToInt32(data, section + 4);
        int pool = section + 8 + (count + 1) * 6;
        var result = new Dictionary<int, string>();
        for (int i = 0; i < count; i++)
        {
            int key = BitConverter.ToUInt16(data, section + 8 + i * 6);
            int offset = BitConverter.ToInt32(data, section + 10 + i * 6);
            int start = pool + offset * 2, end = start;
            while (end + 1 < data.Length && (data[end] != 0 || data[end + 1] != 0)) end += 2;
            result[key] = Encoding.Unicode.GetString(data, start, end - start);
        }
        return result;
    }

    // Writes mod.json, database.json and strings.json into `outDir`; returns the exported car names.
    public static List<string> Export(string fh2Root, string fh3Root, string outDir, IEnumerable<string> cars, bool allMissing, string id, string name, string author)
    {
        using var fh2 = new Db(fh2Root);
        using var fh3 = new Db(fh3Root);
        var fh3Cars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = fh3.Connection.CreateCommand()) { cmd.CommandText = "select MediaName from Data_Car"; using var r = cmd.ExecuteReader(); while (r.Read()) fh3Cars.Add(r.GetString(0)); }
        var wanted = new List<string>(cars);
        if (allMissing)
            using (var cmd = fh2.Connection.CreateCommand()) { cmd.CommandText = "select MediaName from Data_Car order by MediaName"; using var r = cmd.ExecuteReader(); while (r.Read()) if (!fh3Cars.Contains(r.GetString(0))) wanted.Add(r.GetString(0)); }
        if (wanted.Count == 0) throw new ArgumentException("no cars given (names like TOY_2000GT_69, or --all-missing)");
        var tables = new Dictionary<string, Dictionary<string, Dictionary<string, object>>>();
        var keys = new Dictionary<string, string>();
        var exported = new List<string>();
        foreach (var car in wanted)
        {
            using var cmd = fh2.Connection.CreateCommand();
            cmd.CommandText = "select Id, MediaName from Data_Car where lower(MediaName)=lower($n)";
            cmd.Parameters.AddWithValue("$n", car);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) { Console.WriteLine("  not in FH2: " + car); continue; }
            if (fh3Cars.Contains(r.GetString(1))) { Console.WriteLine("  FH3 already has " + r.GetString(1) + ", skipped"); continue; }
            ExportCar(fh2, fh3, r.GetInt64(0), tables, keys);
            exported.Add(r.GetString(1));
        }
        // database.json
        var order = CarTables.Select(t => t.table).Concat(tables.Keys.Where(t => !CarTables.Any(c => c.table == t))).Where(tables.ContainsKey).Distinct().ToList();
        var database = new JsonObject
        {
            ["format_version"] = 2,
            ["target"] = new JsonObject { ["database"] = "media/stripped/gamedbRC.slt", ["game"] = "FH2" },
            ["policy"] = new JsonObject { ["update_conflicts"] = "last_wins", ["id_conflicts"] = "last_wins" },
        };
        var tablesNode = new JsonObject();
        var refs = new Dictionary<string, HashSet<int>>();
        foreach (var table in order)
        {
            var insert = new JsonArray();
            foreach (var row in tables[table].Values)
            {
                var o = new JsonObject();
                foreach (var (column, value) in row)
                {
                    o[column] = value switch { null => null, long l => l, double d => d, string s => s, byte[] b => Convert.ToBase64String(b), _ => value.ToString() };
                    if (StringTables.ContainsKey(table) && value is string text && text.StartsWith("_&") && uint.TryParse(text.AsSpan(2), out uint reference))
                        (refs.TryGetValue(table, out var set) ? set : refs[table] = new HashSet<int>()).Add((int)(reference & 0xffff));
                }
                insert.Add(o);
            }
            tablesNode[table] = new JsonObject { ["key"] = new JsonArray(keys[table]), ["insert"] = insert };
        }
        database["tables"] = tablesNode;
        // strings.json from FH2's per-language string tables
        var languages = new JsonObject();
        string folder = Path.Combine(fh2Root, "media", "stripped", "stringtables");
        if (Directory.Exists(folder))
            foreach (var file in Directory.GetFiles(folder, "*.zip").OrderBy(f => f))
            {
                string language = Path.GetFileNameWithoutExtension(file).ToUpperInvariant();
                if (language is "DEV" or "LOC") continue;
                using var zip = ZipFile.OpenRead(file);
                JsonObject perLanguage = null;
                foreach (var (table, keysWanted) in refs)
                {
                    var entry = zip.GetEntry(StringTables[table]);
                    if (entry == null) continue;
                    using var s = entry.Open(); using var m = new MemoryStream(); s.CopyTo(m);
                    var texts = ReadStringTable(m.ToArray());
                    JsonObject perTable = null;
                    foreach (var key in keysWanted.OrderBy(k => k))
                        if (texts.TryGetValue(key, out var text)) ((perTable ??= new JsonObject()))[key.ToString()] = text;
                    if (perTable != null) ((perLanguage ??= new JsonObject()))[table] = perTable;
                }
                if (perLanguage != null) languages[language] = perLanguage;
            }
        var strings = new JsonObject { ["format_version"] = 1, ["fallback_language"] = "EN", ["languages"] = languages };
        var mod = new JsonObject
        {
            ["format_version"] = 1, ["id"] = id, ["name"] = name, ["version"] = "1.0.0", ["author"] = author ?? "",
            ["description"] = "Forza Horizon 2 cars converted for Forza Horizon 3: " + string.Join(", ", exported),
            ["database"] = "database.json", ["media"] = "media", ["fh3_cars"] = true,
        };
        Directory.CreateDirectory(outDir);
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllText(Path.Combine(outDir, "database.json"), database.ToJsonString(options), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(outDir, "strings.json"), strings.ToJsonString(options), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(outDir, "mod.json"), mod.ToJsonString(options), new UTF8Encoding(false));
        File.WriteAllLines(Path.Combine(outDir, "cars.txt"), exported);
        int rows = tables.Values.Sum(t => t.Count);
        Console.WriteLine($"  exported {exported.Count} cars, {tables.Count} tables, {rows} rows, {languages.Count} languages");
        return exported;
    }
}
