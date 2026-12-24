---
name: stream-assemble-stress-test
description: >-
  Assemble a local throwaway Android and iOS stress-test build: merge
  every open native WebRTC PR, rebuild the Android and iOS plugin
  binaries, merge every open stream-video-unity PR, then copy the whole
  native plugin into the video package. Use when the user asks to
  assemble the stress test, combine open PRs into a test build, or run
  stream-assemble-stress-test.
disable-model-invocation: true
---

# Assemble the stress-test branch

Build one local, disposable pair of branches that matches the two repos
after every hanging PR is merged. This assemble is for the Android and
iOS stress test. It does not need standalone macOS, Windows, or Linux
players, and it does not rebuild those desktop plugin binaries. Leave
this workspace on the video branch so the user can make the Android
and iOS development players.

This command does not run the device sequence. When it finishes, tell
the user to make both players and then run `stream-stress-test` with
`short`, `mid`, or `full`.

GitHub PRs stay open. Merge their branches into the throwaway branches
only. Do not close, approve, or merge any pull request.

## Order

1. Native plugin: throwaway branch from latest `main`.
2. Merge every open native PR. Resolve conflicts as you go.
3. Rebuild the Android and iOS plugin binaries so the merged native
   changes are in those binaries.
4. Video SDK: throwaway branch from latest `main`.
5. Merge every open video PR. Resolve conflicts as you go.
6. Copy the whole native plugin from the native throwaway into the
   video package. Copying only the Android AAR and iOS framework is
   not enough.
7. Verify that the video package plugin matches the native throwaway.
   If any plugin file still differs, the assemble is not ready.
8. The video throwaway is then ready for player builds and the stress
   test.

Do not copy the plugin before the video merges. A video PR may vendor
an older plugin snapshot. The final copy is what makes the video
throwaway contain the latest native plugin.

## Repos

| Role | Checkout | GitHub |
| --- | --- | --- |
| Native plugin | `/Users/daniel/Repos/Workspace/stream_com.unity.webrtc` | `GetStream/com.unity.webrtc` |
| Video SDK (this workspace) | repository root | `GetStream/stream-video-unity` |

Both default branches are `main`. Confirm with `gh repo view` before
branching. If either remote is not that repo, stop.

## Do not

- Push either throwaway branch, open a PR, close a PR, or merge into
  `main`.
- Stash, reset, clean, or otherwise discard uncommitted work in either
  checkout.
- Build inside the existing native checkout. It is often on another
  branch and holds local build trees.
- Rebuild macOS, Windows, Linux, or libwebrtc. Rebuild Android and iOS
  plugin binaries only. This mobile stress test does not load the
  desktop binaries.
- Copy from native `main` or from the existing native checkout. Copy
  from the native throwaway after the rebuild.
- Copy only selected binaries or selected C# files. Copy the whole
  plugin payload listed in step 6.
- Replace the video package's `package.json`, README, changelog,
  license, or third-party notices. Those belong to the SDK.
- Copy Unity `.meta` files or replace their GUIDs.
- Stop a merge just because a conflict happened. Resolve it and
  continue, unless the combined result is unclear.
- Drop one PR's source changes to make a conflict disappear.

## Procedure

Copy this checklist and keep it current:

```text
- [ ] Video workspace is clean enough to switch
- [ ] Open PRs listed for both repos
- [ ] Native throwaway worktree merged, conflicts resolved
- [ ] Android and iOS release binaries rebuilt
- [ ] Video throwaway branch checked out and merged, conflicts resolved
- [ ] Whole native plugin copied, checked, and committed locally
- [ ] Video plugin matches the native throwaway
- [ ] Summary reported; workspace left on the video throwaway branch
```

### 1. Refuse a dirty video workspace

Run `git status --porcelain` in this workspace. If it prints anything,
stop before fetching, merging, or building. Name the dirty paths and
say the switch cannot happen until they are committed or moved by the
user. Do not stash them.

Check again immediately before the video checkout in step 5. The native
build is long, and the tree may have changed.

### 2. List the PRs

Fetch `origin` in both repos. Stamp one id, `YYYYMMDD-HHMM`, and use
the branch name `throwaway/stress-test-<stamp>` in both repos.

List open PRs with `gh pr list --state open --limit 200` and JSON fields
`number,title,isDraft,headRefName,baseRefName`. Sort by number ascending.

- Native: merge every open PR whose base is `main`, drafts included.
- Video: merge every open PR whose base is `main`, drafts included.
- Skip a PR whose base is not `main`, and report it.

Print the merge list, then continue. An empty list means the throwaway
is `origin/main` plus, on the video branch, the copied native plugin.

### 3. Native throwaway

Add a worktree beside the native checkout, from `origin/main`:

```bash
git -C /Users/daniel/Repos/Workspace/stream_com.unity.webrtc fetch origin main
git -C /Users/daniel/Repos/Workspace/stream_com.unity.webrtc worktree add \
  -b throwaway/stress-test-<stamp> \
  /Users/daniel/Repos/Workspace/stream_com.unity.webrtc-stress-<stamp> \
  origin/main
```

In that worktree, fetch each native PR and merge it, ascending by
number:

```bash
git fetch origin pull/<n>/head:refs/pull/<n>/head
git merge --no-ff --no-edit refs/pull/<n>/head \
  -m "throwaway: merge #<n> <title>"
```

If the merge is already up to date, record that and continue.

On conflict, resolve it with the rules in **Conflicts**, finish that
merge commit, then continue with the remaining PRs. Do not start the
rebuild until every native PR is merged.

The native worktree may be dirty after the later rebuild. That is
expected. Do not commit the rebuild in the native repo.

### 4. Rebuild Android and iOS

Rebuild from the native worktree root, Android first, then iOS. The
scripts share `Plugin~/build` and the platform unzip tracker, so they
must not run at the same time. Release is the default. Do not pass
`debug` or `profile`. When a lightweight/fast subagent is available,
delegate the rebuild to it. Always redirect stdout and stderr to log
files (or use a quiet build wrapper) so build output does not flood
context — on exit 0 do **not** read the build logs; on failure inspect
only the error lines and log tail:

```bash
bash BuildScripts~/build_plugin_android.sh > /tmp/webrtc-android-build-<stamp>.log 2>&1
bash BuildScripts~/build_plugin_ios.sh > /tmp/webrtc-ios-build-<stamp>.log 2>&1
```

If the user prefers to run the native builds themselves, stop after
step 3, provide the exact worktree path and commands above, and resume
at step 5 once the binaries are rebuilt.

Run them from the worktree root. `$(pwd)` in those scripts is the repo
root, not `BuildScripts~`.

Before Android:

- Read the two scripts on the throwaway branch.
- If `LIBWEBRTC_DOWNLOAD_URL` would download an older libwebrtc than the
  merged branch's `Documentation~/WebRTC-Upgrade-Mac-Android.md` or
  `Documentation~/WebRTC-Upgrade-Mac-iOS.md` says this plugin must link
  against, stop and ask. Do not let the script replace that tree.
- `build_plugin_android.sh` needs `ANDROID_NDK`. If it is unset, use the
  highest version directory under `$ANDROID_NDK_HOME`,
  `$ANDROID_NDK_ROOT`, `$HOME/Library/Android/sdk/ndk`, or
  `$ANDROID_HOME/ndk`. Record the path. If none exist, stop.
- Let both scripts finish. Do not kill them for being slow.
- iOS needs Xcode. The script copies the **device** framework. The
  simulator lipo in that script stays commented out. Do not re-enable it.

Expected outputs, only after that platform's script exits 0:

- `Runtime/Plugins/Android/libwebrtc.aar`
- `Runtime/Plugins/iOS/webrtc.framework`
- `Runtime/Plugins/iOS/webrtc.framework/PrivacyInfo.xcprivacy`

The iOS rebuild replaces the whole framework, including `Info.plist`,
then copies the privacy manifest back in. If the rebuilt framework has
no privacy manifest, stop and copy nothing.

Also confirm these files exist on the native throwaway before the copy:

- `Runtime/Stream.Unity.WebRTC.Runtime.asmdef`
- `Editor/Stream.Unity.WebRTC.Editor.asmdef`
- `ValidationExceptions.json`

If any of those is missing, stop. A later `rsync --delete` would
otherwise remove the matching file from the video package.

If either script fails, copy nothing. Report the log tail and leave the
video workspace on its current branch.

The rebuild updates those files in the native worktree. Later copies
must take the rebuilt files from disk, not from `HEAD`.

### 5. Video throwaway

Re-check `git status --porcelain`. If it is dirty, stop. The native
worktree stays.

```bash
git fetch origin main
git checkout -b throwaway/stress-test-<stamp> origin/main
```

Merge every open video PR with the same fetch and
`git merge --no-ff --no-edit` form, ascending by number. If the merge
is already up to date, record that and continue.

On conflict, resolve it with the rules in **Conflicts**, finish that
merge commit, then continue with the remaining PRs. Do not copy the
native plugin until every video PR is merged.

### 6. Copy the whole native plugin

Copy from the native throwaway worktree after the Android and iOS
rebuild. Destination package:

`Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc`

Copy every plugin file the video project loads from that package:

- native `Runtime/` → video `Runtime/`
- native `Editor/` → video `Editor/`
- native `ValidationExceptions.json` → video `ValidationExceptions.json`

`Runtime/` includes managed C#, asmdefs, `AssemblyInfo.cs`,
`RegisterPlugin.mm`, and every platform plugin under
`Runtime/Plugins`: Android AAR, iOS framework, macOS dylib, Windows
DLL, and Linux `.so`. `Editor/` includes `BuildProcessor.cs` and the
other Editor scripts. Desktop plugin binaries come from the merged
native throwaway as they are. Do not rebuild them. This assemble is
for the Android and iOS stress test, so those desktop files only need
to stay present in the package.

```bash
NATIVE=<worktree>
DEST=Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc

rsync -a --delete --exclude='*.meta' --exclude='.DS_Store' \
  --exclude='*.dSYM' --exclude='*.dSYM/' \
  "$NATIVE/Runtime/" "$DEST/Runtime/"

rsync -a --delete --exclude='*.meta' --exclude='.DS_Store' \
  --exclude='*.dSYM' --exclude='*.dSYM/' \
  "$NATIVE/Editor/" "$DEST/Editor/"

cp "$NATIVE/ValidationExceptions.json" "$DEST/ValidationExceptions.json"

# `--exclude='*.meta'` keeps destination `.meta` files, so `--delete`
# cannot remove a directory that still holds them. Drop leftover
# directories and `.meta` files whose native source is gone.
for pair in Runtime Editor; do
  src="$NATIVE/$pair"
  dst="$DEST/$pair"
  find "$dst" -depth -type d | while IFS= read -r dir; do
    rel="${dir#$dst}"
    rel="${rel#/}"
    if [ -n "$rel" ] && [ ! -d "$src/$rel" ]; then
      rm -rf "$dir"
      rm -f "$dir.meta"
    fi
  done
  find "$dst" -name '*.meta' | while IFS= read -r meta; do
    target="${meta%.meta}"
    if [ ! -e "$target" ]; then
      rm -f "$meta"
    fi
  done
done
```

`--exclude='*.meta'` keeps the video package's existing `.meta` files
and GUIDs. Do not copy native `.meta` files. Do not copy a dSYM. The
release iOS rebuild does not write one; a leftover
`webrtc.framework.dSYM` from a profile build is still excluded. Do
not copy native `package.json`, README, changelog, license, notices,
`Tests/`, `Samples~/`, `Plugin~/`, or `BuildScripts~/`. Those files
are either SDK package identity or native-repo tooling, and they are
not the plugin the video project loads.

If a copied source file has no sibling `.meta` in the video package,
leave Unity to create it. `--delete` removes a source file the native
plugin no longer contains, but it leaves that file's `.meta`. It also
leaves a removed directory, because the directory still holds excluded
`.meta` files. The cleanup loop above deletes those leftover
directories, their sibling `.meta` files, and any other `.meta` whose
source file or directory is gone.

### 7. Verify the video project has the latest native plugin

The assemble is ready only when the video package plugin matches the
native throwaway. Run these checks after the copy. If any check fails,
fix the copy and run them again. Do not continue to player builds
while a plugin file still differs.

```bash
NATIVE=<worktree>
DEST=Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc

diff -rq -x '*.meta' -x '.DS_Store' -x '*.dSYM' "$NATIVE/Runtime" "$DEST/Runtime"
diff -rq -x '*.meta' -x '.DS_Store' -x '*.dSYM' "$NATIVE/Editor" "$DEST/Editor"
diff -q "$NATIVE/ValidationExceptions.json" "$DEST/ValidationExceptions.json"
```

All three `diff` commands must print nothing and exit 0.

Also confirm:

- `unzip -l` of the AAR lists `jni/arm64-v8a/libwebrtc.so`
- `file` or `lipo -info` on `webrtc.framework/webrtc` includes `arm64`
- `git status --porcelain` shows only files under the vendored package

Commit the copied plugin paths on the throwaway branch:

```text
throwaway: copy rebuilt native WebRTC plugin for the stress test

Copied from <native throwaway branch> after merging open native PRs
and rebuilding Android and iOS. Local only. Do not push.
```

Do not commit anything else. Do not push. Do not skip hooks. If the
commit fails, leave the copied files in the worktree and report the
hook output. Do not amend.

Leave this workspace checked out on `throwaway/stress-test-<stamp>`.
Do not delete the native worktree.

### 8. Report

- Native branch, worktree path, and video branch.
- PRs merged in each repo: number and title. Say when a merge was
  already up to date. Name any PR skipped because its base was not
  `main`.
- Each conflict: files, and how it was resolved.
- `ANDROID_NDK` used, and whether the scripts or an upgrade doc drove
  the build.
- Confirmation that video `Runtime/`, `Editor/`, and
  `ValidationExceptions.json` match the native throwaway, ignoring
  `.meta` files and any `*.dSYM`. If any plugin file differed, the
  assemble is not ready.
- AAR and framework sizes, and the arm64 check.
- Commit hash of the plugin copy, or that it was not committed.
- Next step: build both development players from this branch with the
  ADB test menu, install them, then run `stream-stress-test` with
  `short`, `mid`, or `full`. A merged PR may have moved that menu; use
  the menu on this branch. The run itself is
  `docs/specs/2026-12-16-android-adb-call-recovery-stress.md`.

## Conflicts

Conflicts are expected. Several PRs can edit the same file, and native
PRs often commit rebuilt plugin binaries. Resolve each conflict, finish
the merge, and keep going. The throwaway must contain every listed PR.

1. List the conflicted files.
2. Rebuilt Android and iOS plugin outputs — `*.aar` and
   `webrtc.framework/webrtc`: keep either side and `git add` the
   file. Those binaries are rebuilt after the native merges, so the
   conflicted bytes do not matter.
3. iOS framework text files — `webrtc.framework/Info.plist` and
   `webrtc.framework/PrivacyInfo.xcprivacy`: keep either side and
   `git add` the file, only to finish the merge. The iOS rebuild
   replaces the whole framework and copies the privacy manifest back
   in. A conflict on `Plugin~/PrivacyInfo.xcprivacy` is a source
   conflict and uses rule 5. On the video throwaway, step 6 replaces
   these files from the native throwaway.
4. Desktop plugin binaries — `*.dll`, `*.dylib`, and `*.so`: keep
   either side and `git add` the file, and record which side was
   kept. Two committed builds cannot be combined, and this assemble
   does not rebuild macOS, Windows, or Linux. This is a mobile
   stress test: it builds Android and iOS players only, and it does
   not need standalone desktop binaries. Do not stop the assemble
   for this conflict.
5. Other files: edit the file so both PRs' intended changes remain.
   Do not take ours or theirs for the whole file unless one side is
   only a rebuilt binary.
6. `git commit` the merge with the same
   `throwaway: merge #<n> <title>` message.
7. Continue with the next PR.

Do not use `git merge -X ours` or `git merge -X theirs`.

Stop and report only when both sides changed the same source in a way
you cannot combine without guessing product intent. Leave that merge
in progress, name the files, and do not copy the plugin.
