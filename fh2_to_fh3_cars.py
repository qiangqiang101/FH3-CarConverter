"""Build an FH3 Extra Options car mod from Forza Horizon 2 cars.

Steps (each can be run alone):
  export   pull the cars' database rows out of FH2's gamedb into database.json and their names into
           strings.json (the FH2 add-on format Extra Options already understands)
  convert  run the FH3 car converter (converter/, C#, needs ForzaTech Studio) on every car zip
  tyres    convert the FH2-format tyre assets FH3 still ships (F1, drag, OW_c, white wall)
  manifest write media/zipmanifest.xml = FH3's manifest + the mod's zips (replacing overridden entries)
  all      everything above

Example (PowerShell or bash):
  python fh2_to_fh3_cars.py all --fh2 "D:/Games/FH2/Anthem_1.0.0.64_x64__8wekyb3d8bbwe/Mount" ^
      --fh3 "D:/Games/FH2/Opus_1.0.125.0_x64__8wekyb3d8bbwe/Mount" ^
      --out "D:/Games/FH2/azimuth-windows-2/mods/Forza Horizon 3/FH2Cars" --id fh2-cars --name "FH2 Cars" ^
      TOY_2000GT_69 MER_SLR_05
  python fh2_to_fh3_cars.py all ... --all-missing      (every FH2 car FH3 does not have)

Mod folder names must not contain spaces (FH3 cannot see new files under paths with spaces).
"""
import argparse, json, os, re, sqlite3, struct, subprocess, sys, zipfile

HERE = os.path.dirname(os.path.abspath(__file__))

# Tables of a car, in the order the FH2 add-on packs use; (table, column that names the car).
CAR_TABLES = [
    ('Data_Car', 'Id'), ('CameraOverrides', 'CarId'), ('CarPartPositions', 'Ordinal'), ('Combo_Colors', 'Ordinal'),
    ('Data_Car_Buckets', 'CarId'), ('List_AntiSwayPhysics', 'Ordinal'), ('List_SpringDamperPhysics', 'Ordinal'),
    ('List_UpgradeAntiSwayFront', 'Ordinal'), ('List_UpgradeAntiSwayRear', 'Ordinal'), ('List_UpgradeBrakes', 'Ordinal'),
    ('List_UpgradeCarBody', 'Ordinal'), ('List_UpgradeDrivetrain', 'Ordinal'), ('List_UpgradeEngine', 'Ordinal'),
    ('List_UpgradeMotor', 'Ordinal'), ('List_UpgradeRearWing', 'Ordinal'), ('List_UpgradeRimSizeFront', 'Ordinal'),
    ('List_UpgradeRimSizeRear', 'Ordinal'), ('List_UpgradeSpringDamper', 'Ordinal'), ('List_UpgradeTireCompound', 'Ordinal'),
]
# Rows referenced through an id column: column name -> (table, key column). Rows whose key already exists in
# FH3's database are not exported (Forza keeps these ids stable across games).
REFERENCES = {
    'CarBodyId': ('Data_CarBody', 'Id'), 'CarBodyID': ('Data_CarBody', 'Id'),
    'EngineID': ('Data_Engine', 'EngineID'), 'EngineId': ('Data_Engine', 'EngineID'),
    'DrivetrainID': ('Data_Drivetrain', 'DrivetrainID'), 'DrivetrainId': ('Data_Drivetrain', 'DrivetrainID'),
    'MotorID': ('Data_Motor', 'MotorID'),
    'TorqueCurveID': ('List_TorqueCurve', 'TorqueCurveID'), 'AeroPhysicsID': ('List_AeroPhysics', 'AeroPhysicsID'),
    'AntiSwayPhysicsID': ('List_AntiSwayPhysics', 'AntiSwayPhysicsID'),
    'SpringDamperPhysicsID': ('List_SpringDamperPhysics', 'SpringDamperPhysicsID'),
    'StockWheelID': ('List_Wheels', 'ID'), 'MakeID': ('List_CarMake', 'ID'),
}
# Upgrade tables hanging off an engine/body/drivetrain/motor: (table, column, parent table).
CHILD_TABLES = [
    ('List_UpgradeCarBodyChassisStiffness', 'CarBodyId', 'Data_CarBody'), ('List_UpgradeCarBodyFrontBumper', 'CarBodyId', 'Data_CarBody'),
    ('List_UpgradeCarBodyHood', 'CarBodyID', 'Data_CarBody'), ('List_UpgradeCarBodyRearBumper', 'CarBodyId', 'Data_CarBody'),
    ('List_UpgradeCarBodySideSkirt', 'CarBodyID', 'Data_CarBody'), ('List_UpgradeCarBodyTireWidthFront', 'CarBodyId', 'Data_CarBody'),
    ('List_UpgradeCarBodyTireWidthRear', 'CarBodyId', 'Data_CarBody'), ('List_UpgradeCarBodyWeight', 'CarBodyId', 'Data_CarBody'),
    ('List_UpgradeDrivetrainClutch', 'DrivetrainID', 'Data_Drivetrain'), ('List_UpgradeDrivetrainDifferential', 'DrivetrainID', 'Data_Drivetrain'),
    ('List_UpgradeDrivetrainDriveline', 'DrivetrainId', 'Data_Drivetrain'), ('List_UpgradeDrivetrainTransmission', 'DrivetrainID', 'Data_Drivetrain'),
    ('List_UpgradeEngineCamshaft', 'EngineID', 'Data_Engine'), ('List_UpgradeEngineDisplacement', 'EngineID', 'Data_Engine'),
    ('List_UpgradeEngineExhaust', 'EngineID', 'Data_Engine'), ('List_UpgradeEngineFlywheel', 'EngineID', 'Data_Engine'),
    ('List_UpgradeEngineFuelSystem', 'EngineID', 'Data_Engine'), ('List_UpgradeEngineIgnition', 'EngineID', 'Data_Engine'),
    ('List_UpgradeEngineIntake', 'EngineID', 'Data_Engine'), ('List_UpgradeEngineIntercooler', 'EngineID', 'Data_Engine'),
    ('List_UpgradeEngineManifold', 'EngineID', 'Data_Engine'), ('List_UpgradeEngineOilCooling', 'EngineID', 'Data_Engine'),
    ('List_UpgradeEnginePistonsCompression', 'EngineID', 'Data_Engine'), ('List_UpgradeEngineTurboSingle', 'EngineID', 'Data_Engine'),
    ('List_UpgradeEngineTurboTwin', 'EngineID', 'Data_Engine'), ('List_UpgradeEngineValves', 'EngineID', 'Data_Engine'),
    ('List_UpgradeMotorParts', 'MotorID', 'Data_Motor'),
]
SHARED_TABLES = {t for _, (t, _) in REFERENCES.items()} | {t for t, _, _ in CHILD_TABLES}
STRING_TABLES = {'Data_Car': 'Data_Car.str', 'List_CarMake': 'List_CarMake.str'}
OLD_TYRES = ['tire_OW_F1', 'tire_f1', 'tire_OW_drag', 'tire_drag', 'tire_OW_c', 'tire_OW_WhiteWall']


def connect(root):
    path = os.path.join(root, 'media', 'stripped', 'gamedbRC.slt')
    return sqlite3.connect('file:' + path.replace(os.sep, '/') + '?mode=ro', uri=True)


def columns(db, table):
    return [r[1] for r in db.execute('pragma table_info("%s")' % table)]


def key_of(db, table):
    for r in db.execute('pragma table_info("%s")' % table):
        if r[5]:
            return r[1]
    return columns(db, table)[0]


def rows(db, table, column, value):
    cols = columns(db, table)
    if column not in cols:
        return []
    return [dict(zip(cols, r)) for r in db.execute('select * from "%s" where "%s"=?' % (table, column), (value,))]


def exists(db, table, key, value):
    try:
        return db.execute('select 1 from "%s" where "%s"=? limit 1' % (table, key), (value,)).fetchone() is not None
    except sqlite3.OperationalError:
        return False


def export_car(fh2, fh3, car_id, out):
    """Adds every row describing car `car_id` to `out` (table -> {key: row})."""
    def add(table, key, row):
        out.setdefault(table, {})
        out[table][row[key]] = row

    collected = []
    for table, column in CAR_TABLES:
        key = key_of(fh2, table)
        for row in rows(fh2, table, column, car_id):
            add(table, key, row)
            collected.append((table, row))
    seen = set()
    while collected:
        table, row = collected.pop()
        for column, (ref_table, ref_key) in REFERENCES.items():
            value = row.get(column)
            if value in (None, 0, -1) or (ref_table, value) in seen:
                continue
            seen.add((ref_table, value))
            if exists(fh3, ref_table, ref_key, value):
                continue        # FH3 already has this engine/body/curve/make; keep ids as they are
            for ref_row in rows(fh2, ref_table, ref_key, value):
                add(ref_table, ref_key, ref_row)
                collected.append((ref_table, ref_row))
                for child, child_column, parent in CHILD_TABLES:
                    if parent != ref_table:
                        continue
                    for child_row in rows(fh2, child, child_column, value):
                        add(child, key_of(fh2, child), child_row)
                        collected.append((child, child_row))


def read_string_table(data):
    """FH2 'LSB2' string table: section 0 holds count+1 entries (u16 key, u32 offset in UTF-16 units) and a
    NUL-terminated UTF-16 pool; the last entry is a sentinel."""
    section = struct.unpack_from('<I', data, 20)[0]
    count = struct.unpack_from('<I', data, section + 4)[0]
    entries = [struct.unpack_from('<HI', data, section + 8 + i * 6) for i in range(count)]
    pool = section + 8 + (count + 1) * 6
    out = {}
    for key, offset in entries:
        i = pool + offset * 2
        end = data.find(b'\0\0', i)
        while end >= 0 and (end - i) % 2:
            end = data.find(b'\0\0', end + 1)
        out[key] = data[i:end].decode('utf-16le', 'replace')
    return out


def export(args):
    fh2, fh3 = connect(args.fh2), connect(args.fh3)
    fh3_cars = {r[0].lower() for r in fh3.execute('select MediaName from Data_Car')}
    wanted = list(args.cars)
    if args.all_missing:
        wanted += [r[0] for r in fh2.execute('select MediaName from Data_Car order by MediaName') if r[0].lower() not in fh3_cars]
    if not wanted:
        sys.exit('no cars given (names like TOY_2000GT_69, or --all-missing)')
    tables = {}
    car_ids = []
    for name in wanted:
        row = fh2.execute('select Id, MediaName from Data_Car where lower(MediaName)=lower(?)', (name,)).fetchone()
        if not row:
            print('not in FH2:', name)
            continue
        if row[1].lower() in fh3_cars:
            print('FH3 already has', row[1], '- skipped')
            continue
        export_car(fh2, fh3, row[0], tables)
        car_ids.append(row)
    # database.json
    ordered = [t for t, _ in CAR_TABLES] + [t for t in tables if t not in {x for x, _ in CAR_TABLES}]
    database = {
        'format_version': 2,
        'target': {'database': 'media/stripped/gamedbRC.slt', 'game': 'FH2'},
        'policy': {'update_conflicts': 'last_wins', 'id_conflicts': 'last_wins'},
        'tables': {},
    }
    for table in ordered:
        if table not in tables:
            continue
        database['tables'][table] = {'key': [key_of(fh2, table)], 'insert': list(tables[table].values())}
    # strings.json: text for every _&ref in the string-bearing tables, per FH2 language
    refs = {}
    for table in STRING_TABLES:
        for row in tables.get(table, {}).values():
            for value in row.values():
                if isinstance(value, str) and value.startswith('_&'):
                    refs.setdefault(table, set()).add(int(value[2:]) & 0xffff)
    languages = {}
    folder = os.path.join(args.fh2, 'media', 'stripped', 'stringtables')
    for file in sorted(os.listdir(folder)):
        if not file.lower().endswith('.zip'):
            continue
        language = os.path.splitext(file)[0].upper()
        if language in ('DEV', 'LOC'):
            continue
        with zipfile.ZipFile(os.path.join(folder, file)) as z:
            for table, keys in refs.items():
                if STRING_TABLES[table] not in z.namelist():
                    continue
                texts = read_string_table(z.read(STRING_TABLES[table]))
                for key in sorted(keys):
                    if key in texts:
                        languages.setdefault(language, {}).setdefault(table, {})[str(key)] = texts[key]
    strings = {'format_version': 1, 'fallback_language': 'EN', 'languages': languages}
    os.makedirs(args.out, exist_ok=True)
    json.dump(database, open(os.path.join(args.out, 'database.json'), 'w', encoding='utf-8'), indent=1, ensure_ascii=False)
    json.dump(strings, open(os.path.join(args.out, 'strings.json'), 'w', encoding='utf-8'), indent=1, ensure_ascii=False)
    mod = {'format_version': 1, 'id': args.id, 'name': args.name, 'version': '1.0.0', 'author': args.author,
           'description': 'Forza Horizon 2 cars converted for Forza Horizon 3: ' + ', '.join(n for _, n in car_ids),
           'database': 'database.json', 'media': 'media'}
    json.dump(mod, open(os.path.join(args.out, 'mod.json'), 'w', encoding='utf-8'), indent=2)
    print('exported %d cars, %d tables, %d rows, %d languages' % (len(car_ids), len(database['tables']),
          sum(len(v['insert']) for v in database['tables'].values()), len(languages)))
    open(os.path.join(args.out, 'cars.txt'), 'w').write('\n'.join(n for _, n in car_ids) + '\n')
    return [n for _, n in car_ids]


def car_list(args):
    listed = os.path.join(args.out, 'cars.txt')
    if args.cars:
        return list(args.cars)
    if os.path.exists(listed):
        return [l.strip() for l in open(listed) if l.strip()]
    sys.exit('no cars given and no cars.txt in the mod folder (run export first)')


def converter(args):
    env = dict(os.environ, FORZATECH_STUDIO=args.studio, FH3_ROOT=args.fh3)
    project = os.path.join(HERE, 'converter')
    subprocess.run(['dotnet', 'build', '-nologo', '-v', 'q', project], check=True, env=env)
    return lambda inp, out, source: subprocess.run(
        ['dotnet', 'run', '--no-build', '--project', project, '--', inp, out, source], env=env)


def convert(args):
    run = converter(args)
    cars_dir = os.path.join(args.out, 'media', 'cars')
    os.makedirs(cars_dir, exist_ok=True)
    for name in car_list(args):
        src = os.path.join(args.fh2, 'media', 'cars', name + '.zip')
        if not os.path.exists(src):
            print('no zip for', name)
            continue
        print('==', name)
        run(src, os.path.join(cars_dir, name + '.zip'), args.fh2)


def tyres(args):
    run = converter(args)
    folder = os.path.join(args.out, 'media', 'cars', '_library', 'scene', 'tires')
    os.makedirs(folder, exist_ok=True)
    for name in OLD_TYRES:
        src = os.path.join(args.fh3, 'media', 'cars', '_library', 'scene', 'tires', name + '.zip')
        if os.path.exists(src):
            run(src, os.path.join(folder, name + '.zip'), '-')


def manifest(args):
    original = open(os.path.join(args.fh3, 'media', 'zipmanifest.xml'), 'rb').read().decode('utf-8-sig')
    text = original
    media = os.path.join(args.out, 'media')
    for folder, _, names in os.walk(os.path.join(media, 'cars')):
        for name in sorted(names):
            if not name.lower().endswith('.zip'):
                continue
            full = os.path.join(folder, name)
            data = open(full, 'rb').read()
            end = data.rfind(b'PK\x05\x06')
            entries, size, start = struct.unpack_from('<HIi', data, end + 10)
            rel = os.path.relpath(full, media).lower().replace('/', '\\')
            game_path = 'game:\\media\\' + rel
            line = ('  <Zip version="1" path="%s" priority="80" dirstart="%d" dirsize="%d" direntries="%d" />'
                    % (game_path, start, size, entries))
            pattern = re.compile(r'[ \t]*<Zip [^>]*path="' + re.escape(game_path) + r'"[^>]*/>', re.IGNORECASE)
            if pattern.search(text):
                text = pattern.sub(lambda m: line, text, count=1)
            else:
                close = text.rindex('</ZipFiles>')
                text = text[:close] + line + '\r\n' + text[close:]
    open(os.path.join(media, 'zipmanifest.xml'), 'wb').write(b'\xef\xbb\xbf' + text.encode('utf-8'))
    print('manifest written')


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('step', choices=['export', 'convert', 'tyres', 'manifest', 'all'])
    p.add_argument('cars', nargs='*', help='FH2 MediaNames, e.g. TOY_2000GT_69')
    p.add_argument('--fh2', required=True, help='FH2 Mount folder (contains media/)')
    p.add_argument('--fh3', required=True, help='FH3 Mount folder (contains media/)')
    p.add_argument('--out', required=True, help='mod folder to create (no spaces in the name)')
    p.add_argument('--studio', default=os.environ.get('FORZATECH_STUDIO', r'D:\Games\FH2\ForzaTech.Studio'))
    p.add_argument('--id', default='fh2-cars')
    p.add_argument('--name', default='FH2 Cars')
    p.add_argument('--author', default='')
    p.add_argument('--all-missing', action='store_true', help='every FH2 car that FH3 does not have')
    args = p.parse_args()
    if ' ' in os.path.basename(os.path.normpath(args.out)):
        sys.exit('the mod folder name must not contain spaces')
    if args.step in ('export', 'all'):
        export(args)
    if args.step in ('convert', 'all'):
        convert(args)
    if args.step in ('tyres', 'all'):
        tyres(args)
    if args.step in ('manifest', 'all'):
        manifest(args)


if __name__ == '__main__':
    main()
