# Desktop avatar installation entry point

Desktop v0.2.6-beta.2 adds protocol v1 for local avatar installers. Desktop v0.2.6-beta.1 and earlier do not contain it. A compatible app contains `StreamingAssets/YuiAvatarInstallProtocol.json`. Existing releases can already import VRM through My characters and retain owned copies across ordinary updates.

With the app closed, launch a compatible Mac/Windows executable with one argument:

```text
--yui-import-avatar=/absolute/path/to/MyCharacter.vrm
```

The app uses its normal VRM validator/importer, copies the avatar into AvatarLibrary, persists the selection, and returns to its existing interface. URLs, relative paths, executable files and duplicate import arguments are rejected. The source file can be moved after successful import. The executable, application signature and icon are not modified.

Reinstalling the same bytes reuses the existing character ID when exactly one character owns that appearance. If multiple characters use those bytes, choose the character explicitly in My characters; the installer must not merge them. A different VRM creates a new character. To change an existing character's appearance while retaining its identity, use the app's appearance action.

Desktop library location is remembered per application ID. Before first pinning, an indexed library referenced by the saved custom-avatar path is reused. This prevents a changed platform data-directory choice from hiding newly registered avatars. Existing corrupt indexes are retained and rejected. This is not an automatic merge of arbitrary old data directories, nor a migration of a different personal app's whole profile/history. Do not remove user data when updating.

The installer does not overwrite API credentials, unrelated profiles or conversation files. Character-scoped name and voice settings follow the existing character-selection behavior. Avatar failure leaves the existing selection/index intact. Normal shutdown should precede installation; a launcher must not silently send startup arguments to an already running instance.

VRM avoids Unity AssetBundle's engine/platform coupling, but does not guarantee identical shader/physics behavior or compatibility with all future versions. This protocol does not support Unity project folders, purchase ZIPs, arbitrary plugins or profile/credential replacement.

iOS uses the existing in-app file importer; a desktop installer cannot write into another iOS app's sandbox. Keep application identity unchanged to retain its own user data. Test each supported OS separately; successful Mac execution does not establish Windows native acceptance.
