# Hosting guide

DOORMAN Server tells players' DOORMAN exactly what your server runs and where to download it. Players without DOORMAN join as normal.

## Install

1. Install BepInEx 5 and Blueprinter on the server.
2. Stop the server. Extract the **SERVER** ZIP into the server folder.
3. Start the server.

That's it for most servers. The plugin never downloads anything. It only adds details to your server's public Steam listing.

## What it shares by itself

- A short hash of each gameplay mod file. Players' DOORMAN looks these up in the NOMNOM mod index to find the exact download.
- The GitHub link from each mod's own `doorman.json`.
- The custom maps in your mission rotation, so players can fetch them before the rotation gets there.

To turn these off, set `AdvertiseModSources = false` in `BepInEx/config/kelly.nuclearoption.joincheck.server.cfg`.

## Your link file

Some mods are in neither NOMNOM nor a `doorman.json`. The server log lists them. Rename `BepInEx/config/DOORMAN-host-mod-links.example.json` to `DOORMAN-host-mod-links.json` and fill it in:

```json
{
  "schema": 1,
  "publishedCopy": "",
  "mods": [
    { "id": "com.example.plugin", "github": "https://github.com/Owner/Repo/releases/download/1.0.0/Example.dll" }
  ],
  "maps": [],
  "optional": [
    { "name": "Example UI", "github": "https://github.com/Owner/ExampleUI/releases/download/v1.0/ExampleUI.zip",
      "description": "A handy panel.", "plugin": "com.example.ui" }
  ]
}
```

- **mods:** `id` is the content ID from a player's **Copy report**, or the mod's plugin GUID. Link the exact download where you can. Add `"password"` only for a protected `.7z` or `.zip`, only with the author's permission. Anyone can read it.
- **maps:** extra map keys, such as `cm.swissalps.3363c1ec`. Your rotation's maps are added for you.
- **optional:** client add-ons players can choose to install, up to 16. They are never required. `plugin` lets DOORMAN mark them as installed.

The file is read once at startup. Players' DOORMAN checks every mod download against your server's exact files, so a bad link fails safely. Add-ons get the normal GitHub checksum checks.

## When it doesn't fit

Steam gives each server roughly 1300 bytes of details, shared with other mods. If the log says the links don't fit:

1. Create a public GitHub repository.
2. Put its link in `publishedCopy` and restart.
3. Upload the generated `BepInEx/config/DOORMAN-host-mod-links.published.json` to the repository as `DOORMAN-host-mod-links.json`.

The server then sends a short pointer instead. Upload a fresh copy whenever your mods, rotation or link file change. Don't edit it by hand; its checksum has to match.

## Check it worked

Search the server log for `Mod sources:`. It lists what is shared, which mods rely on NOMNOM and any problems with your file.
