---
name: stream-assemble-stress-test
description: >-
  Assemble a local throwaway stress-test build by merging every open native
  WebRTC PR, rebuilding the Android and iOS plugin binaries, then merging
  latest main plus every open stream-video-unity PR except #248 and #249
  and copying those binaries in. Use when the user asks to assemble the
  stress test, combine open PRs into a test build, or run
  stream-assemble-stress-test.
disable-model-invocation: true
---

# Assemble the stress-test branch

Build one local, disposable pair of branches that contains the newest
unmerged fixes, then leave this workspace on the video branch so the
user can make the Android and iOS development players.

This command does not run the device sequence. When it finishes, tell
the user to make both players and then run `stream-stress-test` with
`short`, `mid`, or `full`.

## Repos

| Role | Checkout | GitHub |
| --- | --- | --- |
| Native plugin | `/Users/daniel/Repos/Workspace/stream_com.unity.webrtc` | `GetStream/com.unity.webrtc` |
| Video SDK (this workspace) | repository root | `GetStream/stream-video-unity` |

Both default branches are `main`. Confirm with `gh repo view` before
branching. If either remote is not that repo, stop.

## Do not

- Push either throwaway branch, open a PR, or merge into `main`.
- Stash, reset, clean, or otherwise discard uncommitted work in either checkout.
- Build inside the existing native checkout. It is often on another branch and holds local build trees.
- Rebuild macOS, Windows, Linux, or libwebrtc from a new checkout. Android and iOS plugin binaries only.
- Copy managed C# from the native repo into the video package.
- Replace Unity `.meta` files or their GUIDs.
- Resolve a merge conflict by picking a side. Stop and report it.

## Procedure

Copy this checklist and keep it current:

```text
- [ ] Video workspace is clean enough to switch
- [ ] Open PRs listed for both repos
- [ ] Native throwaway worktree merged
- [ ] Android and iOS release binaries rebuilt
- [ ] Video throwaway branch checked out and merged
- [ ] Binaries copied, checked, and committed locally
- [ ] Summary reported; workspace left on the video throwaway branch
```

### 1. Refuse a dirty video workspace

Run `git status --porcelain` in this workspace. If it prints anything,
stop before fetching, merging, or building. Name the dirty paths and
say the switch cannot happen until they are committed or moved by the
user. Do not stash them.

Check again immediately before the video checkout in step 4. The native
build is long, and the tree may have changed.

### 2. List the PRs

Fetch `origin` in both repos. Stamp one id, `YYYYMMDD-HHMM`, and use
the branch name `throwaway/stress-test-<stamp>` in both repos.

List open PRs with `gh pr list --state open --limit 200` and JSON fields
`number,title,isDraft,headRefName,baseRefName`. Sort by number ascending.

- Native: merge every open PR, drafts included.
- Video: merge every open PR except **#248** (Dependabot github-actions
  bump) and **#249** (draft GameCI actions, UNI-278). Skip those two
  even if their titles change. Include every other open PR, including
  drafts. Skip them only when the user explicitly includes them in this
  invocation.

Print the merge list and the two excluded PRs, then continue. An empty
list means the throwaway is `origin/main` plus, on the video branch,
the new binaries.

### 3. Native throwaway and binaries

Add a worktree beside the native checkout, from `origin/main`:

```bash
git -C /Users/daniel/Repos/Workspace/stream_com.unity.webrtc fetch origin main
git -C /Users/daniel/Repos/Workspace/stream_com.unity.webrtc worktree add \
  -b throwaway/stress-test-<stamp> \
  /Users/daniel/Repos/Workspace/stream_com.unity.webrtc-stress-<stamp> \
  origin/main
```

In that worktree, fetch each PR and merge it:

```bash
git fetch origin pull/<n>/head:refs/pull/<n>/head
git merge --no-ff --no-edit refs/pull/<n>/head \
  -m "throwaway: merge #<n> <title>"
```

On conflict, stop. Leave the worktree as it is. Do not start the video
merge and do not copy binaries.

Then rebuild from the worktree root, Android first, then iOS. The
scripts share `Plugin~/build` and the platform unzip tracker, so they
must not run at the same time. Release is the default. Do not pass
`debug` or `profile`.

```bash
bash BuildScripts~/build_plugin_android.sh
bash BuildScripts~/build_plugin_ios.sh
```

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

If either script fails, copy nothing. Report the log tail and leave the
video workspace on its current branch.

### 4. Video throwaway

Re-check `git status --porcelain`. If it is dirty, stop. The native
worktree stays.

```bash
git fetch origin main
git checkout -b throwaway/stress-test-<stamp> origin/main
```

Merge every remaining open video PR with the same fetch and
`git merge --no-ff --no-edit` form, ascending by number. On conflict,
stop, do not copy binaries, and say the branch is not ready to build.

### 5. Copy the binaries

Destination package:

`Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins`

```bash
cp <worktree>/Runtime/Plugins/Android/libwebrtc.aar \
  Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins/Android/libwebrtc.aar

rsync -a --delete \
  <worktree>/Runtime/Plugins/iOS/webrtc.framework/ \
  Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins/iOS/webrtc.framework/
```

The sibling `libwebrtc.aar.meta` and `webrtc.framework.meta` stay as
they are. Do not copy a dSYM. Do not copy the other platform binaries.

Confirm both of these before committing:

- `unzip -l` of the AAR lists `jni/arm64-v8a/libwebrtc.so`
- `file` or `lipo -info` on `webrtc.framework/webrtc` includes `arm64`

Commit only those binary paths on the throwaway branch:

```text
throwaway: Android and iOS WebRTC binaries for the stress test

Built from <native throwaway branch> in the native worktree.
Local only. Do not push.
```

Do not commit anything else. Do not push. Do not skip hooks. If the
commit fails, leave the binaries in the worktree and report the hook
output. Do not amend.

Leave this workspace checked out on `throwaway/stress-test-<stamp>`.
Do not delete the native worktree.

### 6. Report

- Native branch, worktree path, and video branch.
- PRs merged in each repo: number and title. Say when a merge was already up to date.
- Excluded video PRs #248 and #249.
- `ANDROID_NDK` used, and whether the scripts or an upgrade doc drove the build.
- AAR and framework sizes, and the arm64 check.
- Commit hash of the binary commit, or that it was not committed.
- Next step: build both development players from this branch with the ADB test menu, install them, then run `stream-stress-test` with `short`, `mid`, or `full`. A merged PR may have moved that menu; use the menu on this branch. The run itself is `docs/specs/2026-12-16-android-adb-call-recovery-stress.md`.
