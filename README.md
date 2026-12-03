<p align="center">
  <img src="docs/assets/banner.svg" alt="Kelly's DOORMAN for Nuclear Option" width="100%">
</p>

<p align="center">
  <a href="../../releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/Kelly-D-Ripper/Kelly-s-DOORMAN?include_prereleases&style=flat-square&color=4fd1c5&label=release"></a>
  <img alt="BepInEx 5" src="https://img.shields.io/badge/BepInEx-5%20(x64%2C%20Mono)-457b9d?style=flat-square">
  <img alt="Requires Blueprinter" src="https://img.shields.io/badge/requires-Blueprinter-f2a541?style=flat-square">
  <img alt="Client and dedicated server" src="https://img.shields.io/badge/client-%2B%20dedicated%20server-7dae7d?style=flat-square">
  <img alt="MIT licence" src="https://img.shields.io/badge/licence-MIT-8a9ba8?style=flat-square">
</p>

<p align="center">
  <b>A server browser and mod manager for Nuclear Option.</b><br>
  "Incorrect version" is a diagnosis, not a treatment plan. DOORMAN tells you what's missing, wrong or extra, then fetches it.
</p>

<p align="center">
  <a href="#-whats-new-in-14">What's new</a> ·
  <a href="#-install">Install</a> ·
  <a href="#-join-a-modded-server">Join a server</a> ·
  <a href="#-features">Features</a> ·
  <a href="#-for-server-hosts">Hosts</a> ·
  <a href="#-for-modders">Modders</a> ·
  <a href="#-building-from-source">Build</a> ·
  <a href="https://discord.gg/FhsqkbgtWS">Discord</a>
</p>

---

## 🆕 What's new in 1.4

In 1.0, DOORMAN told you what was wrong. Now it mostly fixes it for you.

| | |
|---|---|
| 🛠️ **Setup mods** | Downloads what the server needs, shows a progress bar, restarts the game and brings you back to the server page. |
| 🔎 **Finds more mods** | Looks up the server's exact files in the NOMNOM index, and uses GitHub links from the server and from mods themselves. Code mods such as the F-15EX work too, password-protected `.7z` releases included. |
| 🗺️ **Custom maps** | Wake Island, Ironjaw Sound, NOCustomMaps and NOMapLoader set themselves up. Maps in the server's rotation can be fetched before the rotation gets there. |
| 🧩 **Optional add-ons** | Hosts can recommend client extras. They show as **OPTIONAL** with an **Install add-on** button and never block joining. |
| 📂 **Mods menu** | Turn mods on and off, search, save lists, delete several at once and switch between saved versions. |
| 🔗 **Install mod / map** | Paste a GitHub link. Downloads are checked against GitHub's SHA-256 checksum. |
| 🔔 **Updates** | The main menu tells you when DOORMAN or your mods have updates. |
| 🖥️ **DOORMAN Server 1.2** | Shares file hashes, GitHub links and rotation maps, so players get the right files. |

Full history: [RELEASE-NOTES.md](RELEASE-NOTES.md) and the [releases page](../../releases).

## 📦 Install

> Requires **Nuclear Option for Windows**, **[BepInEx 5](https://github.com/BepInEx/BepInEx/releases)** (x64, Mono) and **Blueprinter**. BepInEx and Blueprinter aren't included.

1. Download a ZIP from **[Releases](../../releases)**. GitHub's "Source code" ZIP is not the mod.
2. Close the game. Extract the ZIP into your Nuclear Option folder, merging the `BepInEx` folder. Replace old DOORMAN files and keep your configs.
3. Start the game through Steam.

| Download | For |
|---|---|
| **CLIENT** | Players. |
| **FULL** | Players who sometimes host. Client and server in one. |
| **SERVER** | Dedicated servers. |
| **SOURCE** | The exact source for that build. |

Proton support is experimental. Use **Restart manually** there.

## 🚪 Join a modded server

1. Find the server and press **CHECK MODS**.
2. Press **Setup mods**. DOORMAN downloads what it can. If it asks, press it again to approve.
3. Press **Proceed**. The game restarts and brings you back to the server.
4. Press **Join server**.

Anything DOORMAN can't fetch gets a **Visit GitHub** button. Still stuck? **Copy report** and send it to the host.

## ✨ Features

| | |
|---|---|
| ✅ **Check mods** | See which mods to install, change or remove before joining. Failed joins get a checklist too. |
| 👀 **Show incompatible servers** | Find servers the normal browser hides, including dedicated ones. Showing you an incompatible server doesn't make you compatible. Nice try though. |
| ⭐ **Favourites** | Star your usual servers and filter to **Only favourites**. |
| 🔁 **Restart and return** | After a restart, DOORMAN waits for loading and reopens the server page. |
| 🗂️ **Mod lists** | Save sets for single player or different servers and share the files. |
| 🖼️ **Previews** | Descriptions, pictures, links and prerequisites for mods and maps. |
| ⏪ **Versions** | Go back to a saved copy of a mod. |
| 📋 **Copy report** | A readable report for the host. **F8** reopens the last checklist. |
| 🛟 **Recovery** | Everything is backed up. The [recovery guide](docs/RECOVERY.md) gets you out of trouble. |

## 🖥️ For server hosts

Install the **SERVER** ZIP and restart. That's it for most servers. DOORMAN Server then shares:

- a short hash of each gameplay mod file, so players' DOORMAN finds the exact download,
- each mod's own GitHub link,
- the custom maps in your mission rotation.

For anything else, there's an optional link file for extra mods, archive passwords, maps and optional add-ons. It never downloads anything itself. See the [Hosting guide](docs/HOSTING.md).

## 🧩 For modders

Add a small `doorman.json` beside your DLL or embedded inside it, and your mod gets a description, a picture, up to 6 social links, prerequisites and GitHub updates. Servers also use your GitHub link to send players to your releases. No DOORMAN dependency needed. See the [Modder guide](docs/DEVELOPER.md).

## 🔨 Building from source

Needs the .NET 8 SDK, Nuclear Option, BepInEx 5 and Blueprinter 2.1.1.

```powershell
./Build-Package.ps1 -GameDir 'C:/path/to/Nuclear Option'
```

It runs the regression checks and writes verified CLIENT, FULL, SERVER and SOURCE packages to `dist/`.

---

<p align="center">
  <sub>MIT licence · <a href="docs/RECOVERY.md">Recovery</a> · <a href="docs/HOSTING.md">Hosting</a> · <a href="docs/DEVELOPER.md">Modders</a> · <a href="https://discord.gg/FhsqkbgtWS">Discord</a></sub>
</p>
