# Modder guide

Give your mod a description, picture and social links, and help players find your download. You don't need a DOORMAN dependency or a second version number.

## Mod card

Create `MyMod.doorman.json`:

```json
{
  "plugin": "your.bepinex.plugin.id",
  "name": "My Mod",
  "author": "You",
  "description": "What it adds.",
  "image": "preview.png",
  "links": [
    { "label": "GitHub", "url": "https://github.com/you/MyMod" },
    { "label": "Discord", "url": "https://discord.gg/your-invite" }
  ]
}
```

Copy `plugin` from your `BepInPlugin` attribute and keep it stable. DOORMAN reads the installed version itself. Everything except `plugin` is optional.

Put the files in one folder and release them as a ZIP. Flat ZIPs are fine.

```text
BepInEx/plugins/MyMod/
    MyMod.dll
    MyMod.doorman.json
    preview.png
```

`image` must match the image's filename. Use PNG or JPEG, up to 12 MiB and 8192px per side. 1024px is plenty.

For a standalone `.nobp`, use `"bundle": "actual_internal_bundle_id"` instead of `plugin`.

Prefer everything inside your DLL? Embed the files:

```xml
<ItemGroup>
  <EmbeddedResource Include="MyMod.doorman.json" LogicalName="doorman.json" />
  <EmbeddedResource Include="preview.png" LogicalName="preview.png" />
</ItemGroup>
```

In a single-plugin DLL you can leave out `plugin` and `name`.

## Socials

Each link becomes a button on your card. DOORMAN shows up to **6**, in order, so put your favourites first. Any `https` link works. Keep labels to 32 characters.

```json
"links": [
  { "label": "GitHub", "url": "https://github.com/you/MyMod" },
  { "label": "Discord", "url": "https://discord.gg/your-invite" },
  { "label": "Ko-fi", "url": "https://ko-fi.com/you" },
  { "label": "YouTube", "url": "https://www.youtube.com/@you" },
  { "label": "Patreon", "url": "https://www.patreon.com/you" },
  { "label": "Bluesky", "url": "https://bsky.app/profile/you.bsky.social" }
]
```

Other good ones: Twitch, X, Reddit, Steam Workshop, mod.io, Thunderstore or your own website. Only the first 6 entries are read, so a broken one still uses a slot.

## Help servers send players to you

Servers running DOORMAN Server pass your GitHub link to players who are missing your mod. DOORMAN uses `update.repository`, or the first GitHub link in `links`.

- If your release is in the NOMNOM index, DOORMAN finds it by file hash and installs it for the player.
- If it isn't, the player gets a **Visit GitHub** button pointing at your releases.

Don't replace a released file in place. Servers and players need identical bytes.

## Prerequisites

```json
"requisites": [
  { "plugin": "com.javoski.custommaps", "name": "NOCustomMaps", "repository": "BatongMaster/NOCustomMaps" }
]
```

Use the required mod's plugin ID, or `bundle` for content. `minimumVersion` and `asset` (a GitHub filename or pattern) are optional. Up to 16. BepInEx hard dependencies are automatic.

## GitHub updates

Tag releases with the mod's version, such as `v1.2.3`. To pick a specific download:

```json
"update": { "repository": "you/MyMod", "asset": "MyMod_*.zip" }
```

Automatic updates replace one plugin DLL and its preview files. Multi-component packages need a manual install.

## Map previews

Keep your existing `map.json`. Add a Unity TextAsset named `doorman.json`:

```json
{
  "map": "your-existing-map-id",
  "description": "What players are about to crash into.",
  "image": "preview.png",
  "links": [ { "label": "GitHub", "url": "https://github.com/you/YourMap" } ]
}
```

`map` must match `mapId`. Add both assets to `AssetBundleBuild.assetNames` before building the `.nomap`. Leave out `image` to use the chart. Rebuilding changes the map's `cm.<mapId>.<hash8>` key, so update missions and give servers the same file. Add a line such as `map key: cm.mymap.1a2b3c4d` to the release notes. DOORMAN can then install a new release before NOMNOM lists it, as long as NOMNOM already knows the map.

## Build DOORMAN

Use .NET 8, Nuclear Option, BepInEx 5 and Blueprinter 2.1.1:

```powershell
./Build-Package.ps1 -GameDir 'C:/path/to/Nuclear Option'
```

`-DotnetPath` picks an SDK and `-BlueprinterPath` a validation DLL. Packages go into `dist/`.
