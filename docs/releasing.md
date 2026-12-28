# Releasing

Wake PC is a hobby project. Windows installers are intentionally unsigned.

1. **Bump only what changed.** The Decky plugin version is in `package.json` and
   `PLUGIN_VERSION` in `src/index.tsx`, which must match. The companion version is in
   `windows-native/version.txt`.
2. **Merge after Release checks passes.** From the checkout of that main commit,
   download its `wake-pc-release-assets` artifact into an empty directory.

   ```sh
   gh run download <run-id> -n wake-pc-release-assets -D assets
   ```

3. **Reuse unchanged downloads.** CI rebuilds both components. Never replace a
   published version with different bytes. If both versions changed, skip this step.
   Otherwise run only the command for the component that stayed the same.

   ```sh
   # Only the plugin changed. Reuse the published Windows installers and checksums.
   gh release download <previous-tag> -p 'wake-pc-sleep-bridge-*-setup.exe*' -D assets --clobber

   # Only Windows changed. Reuse the published Decky ZIPs and checksums.
   gh release download <previous-tag> -p 'wake-pc-*.zip*' -D assets --clobber
   ```

4. **Verify the final downloads.** Check that reused files match the published
   GitHub digests. Run the validator after any replacements. It checks both
   versions, the four checksum files, and that the stable download links serve
   the same bytes as the versioned files.

   ```sh
   python3 scripts/validate_release.py assets
   ```

5. **Try it on real hardware.** Install what changed, then do one Sleep and one Wake.
6. **Publish.** Tag both versions, for example `plugin-v1.0.1-bridge-v1.1.1`.
   Describe the changes and tests, and disclose that the Windows installer is unsigned.

   ```sh
   gh release create <tag> assets/wake-pc-* --target <commit> --latest --notes-file notes.md
   ```
