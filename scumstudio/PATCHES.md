# Our patches on top of upstream ScumStudio (MIT, (c) ALLAWI)

All changes live in `src/ScumStudio.Cli/Commands/RenderCommands.Level.cs`
(`scumstudio render level`):

- **`--shots <file>`** — batch render: reads `X,Y,Z,D,out.png` lines and
  renders all of them after a single level load (~50 shots per process
  instead of one process per tile). This is the main speed win.
- **`--sea`** — always draw the sea plane at Z=0 (upstream only draws it
  when terrain dips below sea level).
- **`--no-atmos`** — remove distance fog/haze (sky and sun stay).
- **`--no-shadows`** — no sun shadows.
- Constant camera distance behaviour used by the map pipeline
  (`--dist` fixed regardless of terrain height) — offsets are measured
  and corrected in Python instead.

Build: `dotnet build -c Release` → output exe + dlls land in the repo's
`bin/` folder (already committed, win-x64 only).
