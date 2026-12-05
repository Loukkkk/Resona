# Resona: presence server (Cloudflare Worker)

Friend presence, WebRTC signaling, friend requests and "nudges". It carries no audio and no files, and stores nothing.

## Easiest way: from inside Resona (no Node.js)

Open the **Listen together** page > Friends > "I don't have a server". Resona deploys this exact Worker (`src/index.js`, embedded in the app)
to your Cloudflare account through the Cloudflare API: create a free account, create an access key with the pre-filled link, paste it, done.
The key is only used during the deployment and is never saved. Your friend code then includes the server address (`RSF2-<id>@<host>`),
so your friends only have to paste it in the server box.

## Manual deployment with wrangler (one time only)

```
npm install -g wrangler
wrangler login
cd server/presence
wrangler deploy
```

Wrangler prints the Worker's address, for example `https://resona-presence.<your-subdomain>.workers.dev`.
In Resona, open the **Listen together** page > Friends and paste the WebSocket address:

```
wss://resona-presence.<your-subdomain>.workers.dev/ws
```

All your friends must use the same address. Only the person who deploys the Worker needs a Cloudflare account: friends just paste the address.

## Security

- Each installation signs a challenge with its ECDSA P-256 key, so nobody can impersonate a friend.
- Two people only see and talk to each other if each one has the other in their friend list.
- Limits: 40 friends, 32 KB messages, 80 messages / 10 s per connection.
- Keep an eye on usage in the Cloudflare dashboard (free plan: 100,000 requests / day).
