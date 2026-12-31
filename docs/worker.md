# Restoration worker

The worker does the restorations that people request in the web app. It only makes outgoing calls, so the computer it
runs on needs no open ports.

## Requirements

- Windows and a graphics card with Vulkan. It was built and tested on an AMD Radeon 8060S.
- .NET 10 SDK or later
- `ffmpeg` and `ffprobe` on the PATH
- [Video2X 6.4.0](https://github.com/k4yt3x/video2x/releases/tag/6.4.0): unpack `video2x-windows-amd64.zip` into `tools/video2x`

## Start it

Put the same `WORKER_TOKEN` (at least 20 random characters) in the web app's `.env` and in the worker's `.env` or
environment. Then:

```powershell
dotnet build Simplz.Upscale.csproj -c Release -o bin/worker
bin\worker\Simplz.Upscale.exe --worker http://localhost:8490
```

You can also take the ready-made program from the latest [build](https://github.com/kapiosk/Simplz.Upscale/actions/workflows/build.yml)
(`simplz-upscale-worker`, needs a GitHub account). Put `tools` and `.env` next to it.

### Start it by itself

This starts the worker now and whenever you sign in to Windows, without a window. Its log is `work\worker.log`.

```powershell
powershell -ExecutionPolicy Bypass -File deploy\worker-autostart.ps1
```

Add `-Remove` to undo it. When the app runs in Docker Desktop on the same PC, also turn on "Start Docker Desktop when you
sign in" there.

For an app on another computer the address must be `https`.

## Good to know

- Previews go first. Whole videos run one at a time, and accounts take turns.
- Old tapes took roughly twice their length here; larger pictures take longer.
- If the worker stops, the job goes back in the queue after five minutes and continues from its last finished minute of
  video once the worker is back.
- While a [command-line](command-line.md) batch runs on the same computer, only previews are processed. Add
  `--alongside` to run whole videos anyway.
- Not supported yet: videos filmed with a turned phone.
- After updating the web app, update the worker too. Jobs that use settings an older worker does not know wait, and the
  Jobs page says so.
