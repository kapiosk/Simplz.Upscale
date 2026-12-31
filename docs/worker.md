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

## Redrawing detail (optional)

The "Redraw detail" choice uses [FlashVSR](https://github.com/OpenImagingLab/FlashVSR), a much heavier AI model. Faces,
hair and clothes become far sharper, but the model guesses what the recording does not show, so mix it with the original
(the AI detail setting) and make a preview first. It runs in a container of its own on the worker's computer:

```powershell
docker compose --profile sharpener up -d --build sharpener
```

- It was built and tested on an AMD Radeon 8060S with Docker Desktop. The image takes about 40 GB of disk and the first
  start downloads 6 GB of model files. It used up to 17 GB of graphics memory, and frees it after ten minutes without work.
- On Linux, pass `/dev/kfd` and `/dev/dri` to the container instead of `/dev/dxg` (see `compose.yaml`; not tested).
- Add `sharpener` to `COMPOSE_PROFILES` in `.env` to have it start with the rest.
- It listens on this computer only, on port 8491. Set `SHARPENER_URL` for the worker if you change that.
- Expect about one second per picture for tape, and two for sharper recordings: some 25 to 50 times as long as the video.
- Under Windows this graphics card sometimes gives a program wrong sums from start to finish. The container checks for
  that and starts the model again, so a few "makes mistakes" lines in its log are normal.
- While it is not running, jobs that need it wait and other jobs go on.
- FlashVSR's code and model files are under the Apache 2.0 licence. Its attention step only exists for Nvidia cards, so
  `sharpener/block_sparse_attn.py` does the same with standard PyTorch.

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
