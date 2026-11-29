# Mystic PNG relay

The small server behind Mystic PNG's **Friends** tab: Discord sign-in, friend codes, shared PNGtuber pictures and the
live "who is talking" signal. No audio goes through it. It is a Cloudflare Worker with one SQLite Durable Object.

## Put it online

You need a free Cloudflare account and a Discord application. Run these in this folder.

1. Sign in to Cloudflare, then deploy. The deploy prints the address, `https://mystic-png-relay.<you>.workers.dev`.

   ```powershell
   wrangler login
   ```

   ```powershell
   wrangler deploy
   ```

2. At <https://discord.com/developers/applications>, choose **New Application** and name it Mystic PNG. Under
   **OAuth2**, add the redirect `https://mystic-png-relay.<you>.workers.dev/auth/callback` and save.

3. Give the relay that application's Client ID and Client Secret. Each command asks for the value; don't put either one
   in a file or a chat.

   ```powershell
   wrangler secret put DISCORD_CLIENT_ID
   ```

   ```powershell
   wrangler secret put DISCORD_CLIENT_SECRET
   ```

4. Put the address in `DefaultRelay` in `app/Assets/Mystic/Scripts/Png/PngOnline.cs` and rebuild, so people don't have
   to type it. Until then, the Friends tab has a **Server** box.

5. For people without the app, the website has the same features at `/pngtuber` (in `mystic-site`), with an OBS
   browser source at `/pngtuber-overlay`. Set `RELAY` in `mystic-site/public/pngtuber/relay.js` to the relay's address.
   `WEB_ORIGINS` in `wrangler.toml` lists the websites allowed to use the relay; add any new domain there. While `RELAY`
   is empty the page says it isn't available and the dashboard doesn't link to it.

   Web users keep `/pngtuber` open while streaming: it listens to the microphone and tells the relay when they talk, so
   the OBS source needs no microphone access.

## What is stored

For each account: Discord user id and display name, friend code, friend list, whether sharing is on, expression names,
the pictures (up to 512 KB each; the app uploads them when sharing is on, the website as soon as they are added), where
everyone sits on the website's scene, and the key in the OBS link. Sign-ins last 90 days after last use. The Discord access token is used
once to read the name and is not kept. "Delete my account" in the app removes all of it. **The privacy page needs to
say this before anyone else is invited.**

## Limits

- 50 friends each, 8 on screen at a time, 9 expressions.
- Anyone with a Discord account can sign in once it is online; there is no invite list yet.
- The free plan has daily request limits. Talking changes are small and only sent while sharing, but check usage in the
  Cloudflare dashboard after the first group call.
- Muting in Discord does not mute Mystic PNG: it listens to the microphone itself.

## Try it on one PC

`.dev.vars` holding `DEV_LOGIN=1` allows test sign-ins without Discord, from this PC only. Never deploy with it set
(`wrangler deploy` does not upload `.dev.vars`).

```powershell
wrangler dev --port 8787 --ip 127.0.0.1
```

With that running, `node test.mjs` checks the relay. Two copies of a built Mystic PNG can be friends with each other:

```powershell
.\Mystic.exe -profile one -relay http://127.0.0.1:8787 -devuser Alice
```

```powershell
.\Mystic.exe -profile two -relay http://127.0.0.1:8787 -devuser Bob
```
