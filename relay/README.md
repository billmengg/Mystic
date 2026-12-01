# Mystic PNG relay

The small server behind Mystic PNG's **Friends** tab and the website's `/pngtuber` page: friend codes, shared PNGtuber
pictures and the live "who is talking" signal. No audio goes through it. It is a Cloudflare Worker with one SQLite
Durable Object. People sign in with their Mystic account (from the website), so only invited people can use it.

## Put it online

You need a free Cloudflare account. Run these in this folder.

1. Sign in to Cloudflare, then deploy. The deploy prints the address, `https://mystic-png-relay.<you>.workers.dev`.

   ```powershell
   wrangler login
   ```

   ```powershell
   wrangler deploy
   ```

2. Make the secret the relay and the website share. This script gives it to the relay and copies it to your clipboard,
   without printing or saving it:

   ```powershell
   .\set-secret.ps1
   ```

3. In Vercel, add to `mystic-site` for Production: `RELAY_SECRET` (the same value) and `RELAY_URL` (the relay's
   address).

4. Put the address in `RELAY` in `mystic-site/public/pngtuber/relay.js` and push. The dashboard then shows **Mystic
   PNG** next to **Mystic Stream**.

5. Put the address in `DefaultRelay` in `app/Assets/Mystic/Scripts/Png/PngOnline.cs`, rebuild and release, so the app
   gets its Friends tab. While it is empty, the app has no Friends tab unless started with `-relay`.

`SITE_URL` and `WEB_ORIGINS` in `wrangler.toml` name the website; change both if its domain changes.

Web users keep `/pngtuber` open while streaming: it listens to the microphone and tells the relay when they talk, so
the OBS source (`/pngtuber-overlay`) needs no microphone access.

## What is stored

For each account: Mystic account id and display name, friend code, friend list, whether sharing is on, expression names,
the pictures (up to 512 KB each; the app uploads them when sharing is on, the website as soon as they are added), where
everyone sits on the website's scene, and the key in the OBS link. Sign-ins last 90 days after last use. "Delete PNGtuber data" removes all of it; the Mystic account stays. The website's privacy page says this.

## Limits

- 50 friends each, 8 on screen at a time, 9 expressions.
- Deleting a Mystic account on the website doesn't remove its relay data or end its relay sign-in by itself.
- The free plan has daily request limits. Talking changes are small and only sent while sharing, but check usage in the
  Cloudflare dashboard after the first group call.
- Muting in Discord does not mute Mystic PNG: it listens to the microphone itself.

## Try it on one PC

`.dev.vars` holding `DEV_LOGIN=1` allows test sign-ins without the website, from this PC only. Never deploy with it set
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
