# FH3 Car Converter

`fh3cars` converts Forza Horizon 2 and Forza Motorsport 5 cars so that Forza Horizon 3 can load them through
Extra Options (the FH3 mod loader). Models, textures,
carbin, paint zones, lights, driver animations and the mod folder around them are rewritten to FH3's formats.

It needs ForzaTech Studio (for the bundle and swatchbin libraries) and the .NET 9 SDK. It never changes the source
zips.

## Build

```
cd converter
dotnet build -c Release                       # developer build
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ../dist
```

`FORZATECH_STUDIO` (or `--studio`) points at the ForzaTech Studio folder (default `D:\Games\FH2\ForzaTech.Studio`).
`FH3_ROOT` / `--fh3` is FH3's `Mount` folder and `FH2_ROOT` / `--fh2` FH2's.

## Use

```
fh3cars pack "<pack folder>" "<new mod folder>"      an FH2-format car pack -> FH3 mod
fh3cars fh2 "<new mod folder>" CAR1 CAR2 ...          Forza Horizon 2 cars -> FH3 mod (or --all-missing)
fh3cars tyres "<mod folder>"                         FH3's old tyre assets converted into the mod
fh3cars manifest "<mod folder>"                      media\zipmanifest.xml for the mod's zips
fh3cars car "<in.zip>" "<out.zip>" [options]         one car zip
```

Options for `car` and the pack commands:

| Option | Meaning |
|---|---|
| `--car-id <n>` | the car's id in the pack's `database.json`, when it differs from the carbin's (moves the upgrade ids so the wings and bumpers are found) |
| `--driver-raise <m>` | move the borrowed driver up (negative = down) |
| `--driver-scale <f>` | shrink the driver for shallow cockpits |
| `--driver-recline <deg>` | lean the driver back |
| `--hands-lower <m>` / `--hands-spread <m>` | pitch the arms down / move the hands outward along the wheel |
| `--driver-donor <FH3 car>` | whose driver animations to borrow (default BAC_Mono_14 for centred seats) |

Maintenance commands: `--guids` (relearn `param_guids.txt`), `--donors` (rebuild `driver_donors.txt`) and
`--mkswatch <rgba> <w> <h> <out>` (raw RGBA to a BC7 swatchbin, e.g. for a pack's banner pictures).

`fh2_to_fh3_cars.py` runs the same pipeline from Python for development.

## What the converter does

Path and material mapping to FH3's library, vertex layouts (tangent frames and the packed normal-x), paint zones to
FH3 carcolors presets, livery decals (mask layout for single-colour decals, FH3's plain texture slot for full-colour
sheets), mirror glass, tail-light bulbs plus `Lights.bin`/`LightPresets.bin`, `wheel_blur` and axle helper meshes,
driver animations retargeted from an FH3 car, carbin id remapping and the zip manifest. See the comments at the top of
each source file.

## Known gaps

* **Steering wheel axis.** On cars whose steering spindle bone has local Z along the column, FH3 turns the wheel about
  the wrong axis (it flips face up / face down when you steer). An experimental fix is in `WheelAxisRotate.cs` and the
  wheel-pose block of `Program.cs`, switched on with the environment variable `FTCAR_WHEELAXIS=rot`. The wheel then
  stands upright and turns about the column, but the grips and the centre piece come out separated, so it is not
  finished and is off by default.
* **Spinning wheels.** The FM5 `wheel_blur` meshes are hidden (they draw as black cylinders), so wheels show no spoke
  blur at speed. FH3 keeps its own blur mesh with its own material; using that instead is untried.
* Lights are copied from an FH3 car's rain light; cars with several light channels get only that one.

The conversion rules and what each step changes are described in `docs/FH3-car-conversion.md` of the Extra Options
repository.
