# Web app

The [quick start](../README.md#quick-start) gets it running. All settings are in `.env`; `.env.example` explains each one.
After a change, run `docker compose up -d`.

## Accounts

The first account needs the setup code and becomes the admin. The admin invites everyone else on the People page.

## Admin

The admin has an Admin page with totals, general limits and every account. It shows amounts, never the titles of other
people's videos.

**Processing minutes.** Off at first, so nobody has a limit. When it is on, each account gets a number of minutes per
month (UTC). Minutes count while the worker is busy with that account's videos, previews included. Jobs that fail are free;
cancelled jobs cost the time they took. The admin can also give extra minutes, which are used after the monthly ones and
do not expire. A job that has started always finishes, and what it uses beyond the balance is taken off the next minutes.
Jobs of someone without minutes wait and do not hold up others.

**Storage.** A limit in GB for the app's own storage. An account's own bucket does not count.

**One account.** Both limits can be set for a single account: empty follows the general limit, -1 means none. Admins have
no limit unless one is set for them.

**Referrals.** Off at first. When on, members get a personal invitation link on Account → Processing minutes. The new
member starts with extra minutes, and whoever invited them earns some when that member's first whole video is finished.
Email addresses are not verified, so keep the number of new members per person low.

**Suspending** an account signs it out within a minute and stops its share links, tokens and waiting jobs. Nothing is deleted.

## Adding videos

Upload them in the browser. To add files that are already on the server, skip the browser:

```
docker compose run --rm -v "C:/Users/me/Videos:/import:ro" web import "/import/Holiday.mp4"
```

Add `--owner <email>` before the file names when there are several accounts. Files already in the library are skipped.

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
list videos, start previews and restorations, follow or cancel jobs, and manage links and account shares. It cannot
delete videos.

Claude on the web and phone need OAuth sign-in, which the app does not have yet.

## Going online

- **Home network:** set `BIND=0.0.0.0` and open `http://<this computer's address>:8490`. The connection is not encrypted.
- **Internet:** put a reverse proxy with HTTPS in front and set `BEHIND_PROXY=true`. Only do that when the app cannot be
  reached around the proxy, because it then trusts the visitor address that the proxy sends.

## Backups

Back up both the database and the bucket. The keys of the encrypted streams are in the database.
