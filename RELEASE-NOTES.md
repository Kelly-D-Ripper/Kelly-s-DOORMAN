# Kelly's DOORMAN 2.0

## RC39 candidate

- Setup mods recognises Shipyard's exact Blueprinter 2.1.2 build and follows its startup completion.
- When another installer replaces a plugin under a new filename, startup can skip an unstarted update for the missing old filename. The installed DLL and cached download are retained.
- Install the FULL package to update both the client and startup helper.

## RC38

- **Setup mods** can now open a host-linked AES-256 ZIP containing one DLL, including the Su-33M release. The client checks the archive and verifies the DLL against the server before staging it.
- DOORMAN Server remains at 1.2.0.

Everything since 1.0. In 1.0, DOORMAN told you what was wrong. Now it mostly fixes it for you.

## For players

- **Setup mods downloads what you're missing.** It works from the server's exact file list or a NOSMR report, shows a progress bar, then restarts and brings you back to the server.
- **More servers, more downloads.** DOORMAN finds the server's mods in the NOMNOM index by file hash, and uses GitHub links from the server and from mods themselves. That includes code mods such as the F-15EX, password-protected `.7z` releases included.
- **Custom maps.** Wake Island, Ironjaw Sound, NOCustomMaps and NOMapLoader set themselves up. DOORMAN also spots maps in the server's rotation you don't have yet, and can fetch a newer Swiss Alps release before NOMNOM lists it.
- **Optional add-ons.** Hosts can recommend client extras. They show as **OPTIONAL** with an **Install add-on** button and never block joining.
- **Mods menu.** Turn mods on and off, search, save lists, delete several addons with one restart and switch between saved versions.
- **Install mod / map.** Paste a GitHub link. Downloads are checked against GitHub's SHA-256 checksum.
- **Updates.** The main menu tells you when DOORMAN or your mods have updates. DOORMAN can update itself when its helpers haven't changed.
- **Fixes.** Modded aircraft getting different network IDs, Su-30 downloads, the restart button doing nothing, and a lot of text escaping its boxes.
- **Quieter checklist.** It shows what you need to act on. The rest goes in **Copy report**.

## For hosts

DOORMAN Server is now 1.2.0.

- Shares a short hash of each gameplay mod file and each mod's `doorman.json` GitHub link, so players can download your exact files.
- Shares your mission rotation's custom maps.
- New optional `DOORMAN-host-mod-links.json` for mods nothing else covers, archive passwords, extra maps and optional add-ons.
- Supports Blueprinter 2.1.2 fingerprints.
- Still makes no network requests.

See the [Hosting guide](docs/HOSTING.md).

## For modders

Your `doorman.json` GitHub link now helps servers send players to your releases. Cards show up to 6 social links. See the [Modder guide](docs/DEVELOPER.md).

## Install

Install BepInEx 5 and Blueprinter. Close the game, extract **FULL** (players who sometimes host) or **CLIENT** (players) into your Nuclear Option folder, replace old DOORMAN files and keep your configs. Dedicated servers use **SERVER**.

Coming from RC36? The in-game updater should handle this one. From 1.0 or older candidates, install the full package manually.

Proton support is still experimental. Use **Restart manually** there.
