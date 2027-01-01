# Is Syncing Safe?

[简体中文](sync-security.md)

**Everything is end-to-end encrypted. Only your own computers can open it**, whichever way they connect.

## What the server can see

When your computers aren't on the same network, they can sync through a server. All it does is pass data along:

| It can see | It can't see |
| --- | --- |
| Your membership or invite code | What you copied |
| IP addresses | File names |
| Which computers belong together | Computer names |
| When they're online and how much they send | Which app you copied from |

The server stores no content, and it doesn't hold anything for computers that are offline. Whatever they miss is sent by your own computer once both are online.

The server has no name, email or payment details, only your membership code. The shop knows who bought which code, but it can't see what you sync either.

## You don't need a server

On the same network, content goes straight between your computers, with no server and no account. Syncing over the same Wi-Fi, Tailscale, or your own relay server is always free with no limits; only the official Z-Market relay requires PastePlus Membership.

Tools like Tailscale sometimes pass traffic through their own servers, which can't read it either.

## Can someone else get in?

- To add a device on the same network, you compare the same 6-digit number on both computers.
- On different networks you use a connection code. It works once within 24 hours and only exists after you click Get a Code. The server never sees it and can't work it out. Don't share it while it's unused. If you sent it to the wrong person, click Cancel.
- Sharing your membership code with friends is fine. A membership code only opens the server; pairing decides who syncs with whom. People on the same code only see how many computers are using it.
- Even if your spare key leaks, nobody can use it to join through the server until you allow it on a computer you already have.
- Keep the spare key (formerly the recovery code) as safe as a password. Someone who has it and can reach your home network can join without asking.
- A device you remove gets nothing new. What it already received can't be taken back.

## Don't take our word for it

The code is public. Read it yourself, or have a friend or an AI check it:

- [Encryption code (macOS)](../Sources/PastePlusSync)
- [Encryption code (Windows)](../windows/src/PastePlus.Sync)
- [Server code](../relay)
- [Design notes](superpowers/specs/2026-12-23-cross-device-sync-design.md) (Chinese)

Nobody can prove which code a remote server really runs. That's why the server never gets the keys: even a tampered one can't read your content.

Still unsure? [Use your own server](../relay/README.md#english). It's free software.

Found a security problem? Please report it as described in [SECURITY.md](../SECURITY.md).
