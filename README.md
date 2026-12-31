# Simplz.Upscale

A private home for old family videos. It restores tapes and film, upscales them on your own graphics card, and lets
you share them without handing out the files.

[![Build](https://github.com/kapiosk/Simplz.Upscale/actions/workflows/build.yml/badge.svg)](https://github.com/kapiosk/Simplz.Upscale/actions/workflows/build.yml)

![The library](docs/images/library.jpg)

## What it does

- **Restores and upscales.** Corrects faded colour scene by scene, removes noise and damaged edges, cleans the sound,
  and sharpens the picture with Real-ESRGAN, or redraws fine detail with FlashVSR. Try it on ten seconds and compare before and after first.
- **Keeps a library.** Accounts by invitation, uploads that survive a dropped connection, playback on phone and computer.
- **Shares safely.** Links that are view-only, expire, and can have a password and the viewer's name over the picture.
- **Shows its work.** A [Jobs page](docs/images/jobs.jpg) with live progress and the time left.
- **Edits.** [Projects](docs/projects.md) put pieces of videos after each other on a timeline, with text, pictures, other
  videos and music in layers. Your browser shows the result while you edit.
- **Plays 360 video.** Look around with a mouse, by moving your phone, in a cardboard viewer or with VR glasses. Cut 360 clips
  for YouTube and VLC straight from Insta360 files.
- **Handles 360 video and car events.** Joins Insta360 files, finds each [passing car](docs/passing-cars.md), makes a shot
  that follows it, and blurs number plates.
- **Keeps you in charge.** An [admin page](docs/images/admin.jpg) with processing minutes, storage limits per account, referral
  links, and extra minutes or storage for sale through Stripe.
- **Finds things again.** Albums, people, dates and search, which only the owner sees.
- **Looks after itself.** Automatic backups to another drive, two-step sign-in, and a message when a video is finished.
- **Works with Claude.** An MCP server lets Claude do the same work: restore, edit, cut clips and manage shares.
- **Stores where you like.** A bundled bucket, any S3-compatible service, or Azure. Each account can also use its own
  S3 bucket.

Your originals are never changed.

## How it fits together

```
 phone or computer ──►  web app (container) ──►  PostgreSQL
                             ▲        └────────►  S3 or Azure storage
                             │ outgoing calls only
                        worker (your PC with a graphics card: FFmpeg + Video2X)
```

The web app runs anywhere Docker does. The worker needs a graphics card with Vulkan, so it runs on an ordinary Windows
PC, which can be at home while the app is hosted elsewhere. You can also use the restoration tool alone, from the
command line.

## Quick start

You need Docker.

1. Copy `.env.example` to `.env`. Fill in `DB_PASSWORD`, `SETUP_CODE`, `WORKER_TOKEN` and the two `STORAGE_S3_` keys
   with long random values.
2. Run `docker compose up -d --build`.
3. Open <http://localhost:8490/account/register> and create the first account with the setup code. It becomes the admin.
4. To restore videos, [start the worker](docs/worker.md).

Only this computer can open the app at first. [Going online](docs/web-app.md#going-online) explains how to change that.

## Documentation

- [Web app](docs/web-app.md): settings, limits, selling, storage, sharing, Claude, backups, going online
- [Projects, clips and 360 viewing](docs/projects.md): the timeline, layers, 360 clips, Cardboard and VR glasses
- [360 video and passing cars](docs/passing-cars.md): joining Insta360 files, shots of each car, blurring plates
- [Restoration worker](docs/worker.md): requirements and setup
- [Command-line tool](docs/command-line.md): restoring without the web app, and every setting

## Development

The web app is ASP.NET Core on .NET 11 with PostgreSQL. The restoration tool is a .NET console program with no packages.

```
dotnet build Simplz.Upscale.csproj
dotnet build src/Simplz.Upscale.Web
bash tests/run.sh
dotnet run --project tests/Cars
python tests/e2e.py <url> <setup code> <worker token> <address of the fakes>
python tests/backup.py <env file>
```

`tests/run.sh` runs the three tests below it on throwaway copies. The first checks finding cars and blurring plates on
generated clips. The second goes from sign-up to deletion. It needs FFmpeg and an **empty, throwaway** copy of the app started with
`tests/compose.fakes.yaml`, which plays the part of Stripe, ntfy and an email server. The third destroys a copy of its
own and restores it from its backup. Every push builds both programs and runs all of this on S3 storage and the Azure
storage emulator.

## Built with

[Video2X](https://github.com/k4yt3x/video2x) (AGPL-3.0, downloaded separately and run as its own program),
[FFmpeg](https://ffmpeg.org), [hls.js](https://github.com/video-dev/hls.js) (Apache-2.0, included) and
[SeaweedFS](https://github.com/seaweedfs/seaweedfs) (Apache-2.0). Number plates are found with a model from
[open-image-models](https://github.com/ankandrew/open-image-models) and
[ONNX Runtime](https://github.com/microsoft/onnxruntime) (both MIT).

## Licence

[GNU Affero General Public License 3.0](LICENSE). You may use, change and host it, also commercially. If you host a changed
version for others, you have to offer them its source code: the link is at the bottom of every page, set by `SOURCE_URL`.
