# Web app

The [quick start](../README.md#quick-start) gets it running. All settings are in `.env`; `.env.example` explains each one.
360 cameras and shots of passing cars have [their own page](passing-cars.md).
After a change, run `docker compose up -d`.

## Accounts

The first account needs the setup code and becomes the admin. The admin invites everyone else on the People page.
Someone who forgot their password gets a link from the admin there. On the server, `docker compose run --rm web reset-link
someone@example.com` prints the same link, also for the admin's own account.

**Two-step sign-in** is on the Account page: after the password, you type a code from an authenticator app. You also get
ten recovery codes. The admin can turn it off for a member who lost both. Turn it on before the app goes on the internet.

## Admin

The admin has an Admin page with totals, general limits and every account. It shows amounts, never the titles of other
people's videos.

**Processing minutes.** Off at first, so nobody has a limit. When it is on, each account gets a number of minutes per
month (UTC). Minutes count while the worker or the server is busy with that account's videos: restorations, previews, projects,
clips, 360 video and passing cars. Account → Minutes and storage lists what each piece of work took. Jobs that fail are free;
cancelled jobs cost the time they took. The admin can also give extra minutes, which are used after the monthly ones and
do not expire. A job that has started always finishes, and what it uses beyond the balance is taken off the next minutes.
Jobs of someone without minutes wait and do not hold up others.

**Storage.** Each account may keep 10 GB in the app's own storage, unless you change it; empty means no limit. Original
files and restored videos count. The streaming copies do not, but they take up to about as much space again. An account's
own bucket has no limit. When storage is full, videos stay and keep playing, but nothing new can be added.

**Taking turns.** Previews go first. Then accounts take turns, so one person with many videos does not hold up the others.

**One account.** Both limits can be set for a single account: empty follows the general limit, -1 means none. Admins have
no limit unless one is set for them.

**Referrals.** Off at first. When on, members get a personal invitation link on Account → Processing minutes. The new
member starts with extra minutes, and whoever invited them earns some when that member's first whole video is finished.
Email addresses are not verified, so keep the number of new members per person low.

**Suspending** an account signs it out within a minute and stops its share links, tokens and waiting jobs. Nothing is
deleted. A storage subscription keeps running at Stripe; cancel it there if you want that too.

## Selling minutes and storage

Members can buy extra minutes, paid once, and extra storage, paid monthly. The payment happens on Stripe's own page.

1. Put the secret key of your Stripe account in `.env` as `STRIPE_SECRET_KEY`, and run `docker compose up -d`. Begin with a
   test key (`sk_test_…`); with Stripe's test cards nothing is really charged.
2. On the Admin page, turn on "Limit processing minutes" if you want to sell minutes, and add what you sell under "For sale".

Members then see it on Account → Minutes and storage, and can cancel storage there. Whoever has no limit is offered nothing.
The app asks Stripe about payments every minute and about subscriptions every hour, so Stripe does not have to reach it.
If a monthly payment finally fails, the extra storage stops counting; no video is deleted. Refund people in Stripe.

The app does not work out taxes, write your terms, or send invoices. Settle that before you sell.

## Adding videos

Upload them in the browser. To add files that are already on the server, skip the browser:

```
docker compose run --rm -v "C:/Users/me/Videos:/import:ro" web import "/import/Holiday.mp4"
```

Music, sounds and pictures (MP3, WAV, JPEG, PNG and more) can be uploaded too, for use in [projects](projects.md).

Add `--owner <email>` before the file names when there are several accounts. Files already in the library are skipped.

## Finding videos

On a video's page, the owner can add when it was filmed (a year is enough), albums and people. The library can then be
searched, filtered and put in order of filming. Restored versions take all of this over. Nobody else sees albums, people or dates.

New videos start with what their title says: a date ("1987", "2003-06-14", "14.06.2003"), an occasion such as Christmas or a
birthday, and any album or person you already use. For the rest, [connect Claude](#claude-mcp) and ask it to "tag my new videos":
it looks at 16 still pictures from each one and adds albums, and dates or names it can read on the screen. Those pictures then
go to Anthropic as part of your conversation with Claude; nothing is sent unless you ask.

## Notifications

The Jobs menu shows how many results are new. On Account → Notifications, each person can also choose:

- **ntfy**, a free phone app. Choose a long random topic: anyone who knows it can read the messages, which contain the
  video's title. An ntfy server on your own network needs `ALLOW_PRIVATE_STORAGE=true`.
- **Email**, once `EMAIL_FROM` and either `BREVO_API_KEY` or the `SMTP_` lines in `.env` are filled in. With Brevo, verify
  the sender there first. To try it, use "send a test" on Account → Notifications: an admin also sees why a test failed.

## Storage

**For the whole app.** By default a bundled bucket (SeaweedFS) is used. For your own bucket or Azure, remove the
`COMPOSE_PROFILES` line in `.env` and fill in the `STORAGE_` lines. Existing videos are not moved.

**For one account.** On Account → Storage, anyone can connect their own bucket at Amazon or another S3-compatible
service. The app tests it first by storing, reading and deleting a small file. New videos then go there; earlier ones
stay where they are and keep playing. Previews and restored videos follow the same choice.

- The secret key is encrypted in the database. The encryption keys are in the same database, so protect it and its backups.
- For safety, only `https` addresses on the public internet are accepted. `ALLOW_PRIVATE_STORAGE=true` also allows
  storage on your own network, such as a NAS. Leave it off unless you trust every account.
- Whoever runs the server can still technically read the videos, because the app prepares and streams them.

Keep every bucket private. The app never links to it.

## What "view only" means

The viewer gets an encrypted stream through addresses that expire, only work in their own browser, and stop when the
share is removed. The original file is never sent, and there is no download button. This stops ordinary saving. It
cannot stop screen recording, or a skilled person who captures the stream while watching.

## Claude (MCP)

The app is an MCP server at `/mcp`. Create an access token on the Account page; it shows the command that connects
Claude Code. A token acts as the account that made it, and is read-only unless "Allow changes" is ticked. Claude can then
list videos, look at pictures from them and describe them, start previews and restorations, follow or cancel jobs, upload files, make and change [projects](projects.md), cut clips, join 360 recordings, make
[shots of passing cars](passing-cars.md), manage links and account shares, and say how many minutes everything took. It cannot
delete videos. Its work costs the same minutes as work started on the pages.

Claude on the web and phone need OAuth sign-in, which the app does not have yet.

## Going online

- **Home network:** set `BIND=0.0.0.0` and open `http://<this computer's address>:8490`. The connection is not encrypted.
- **Internet:** put a reverse proxy or tunnel with HTTPS in front, and set `PUBLIC_URL=https://videos.example.com` and
  `BEHIND_PROXY=true`. Links you share, invites and notifications then use that address, also when you make them at home,
  and visitors who come without HTTPS are sent to it. The app trusts the visitor address that the proxy sends, so whoever
  can reach it around the proxy can get past the limit on sign-in tries per address (accounts still lock after eight).
- **Cloudflare:** check its terms before sending much video through it. `VIDEO_OVER_CLOUDFLARE=false` stops playing for
  visitors who come that way, including through share links. Downloads still go through it, for those allowed to download,
  and videos still play at addresses that do not pass through Cloudflare. Set `PUBLIC_URL` to such an address, and the
  pages people open through Cloudflare lead there with a "Watch this video" button.
- **Tailscale Funnel:** `tailscale funnel --bg 8490` gives the app a public HTTPS address without Cloudflare. It only answers
  to its own `ts.net` name, so a domain of yours cannot point to it; let your domain redirect there instead.

## Backups

Put the backup on another drive than Docker's. In `.env`:

```
BACKUP_FOLDER=D:/Backups/Simplz.Upscale
COMPOSE_PROFILES=local-bucket,backup
```

Then run `docker compose up -d`. New videos are copied within a minute or so, and the database is saved once a day for the
last 14 days. The Admin page shows whether it works. The copies are ordinary video files under their original names, so
they are also useful without the app.

- A deleted video stays in the backup for 30 days (`BACKUP_KEEP_DAYS`).
- Videos in someone's own bucket and short previews are not copied.
- The database file holds the keys and password hashes: keep the folder private. On Linux only root can read it. Keep a
  copy of `.env` as well.
- A second drive does not protect against fire or theft. Copy the folder somewhere else now and then.

**Restoring** onto a new, empty installation with the same `.env`:

```
docker compose up -d db bucket
docker compose run --rm backup restore 2026-12-28.dump
docker compose run --rm web restore-videos
docker compose up -d
```

Use the newest file in the backup's `database` folder. The app then prepares the videos for watching again.
