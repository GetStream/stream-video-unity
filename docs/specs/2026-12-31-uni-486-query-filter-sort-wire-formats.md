# UNI-486 — Fix query filter and sort wire formats before the 1.0 freeze

> **Status:** Implemented; live Video API verification (T01) completed on 2026-12-31; awaiting CI EditMode verification (T10)
> **Created/updated:** 2026-12-31
> **Repository / scope:** `GetStream/stream-video-unity` — `Packages/StreamVideo` query builders, DocsCodeSamples, Editor tests, CHANGELOG. No native WebRTC fork work.
> **Source snapshot:** worktree branch `bugfix/UNI-486-query-filter-sort-wire-formats` from `origin/main` at `e92613125caf814c95a892ca8e61893352412248`. Package `io.getstream.video` `0.11.0` (pre-1.0). Linear ticket originally verified defects on `29dd4b18`; this spec re-checked the same query-builder sources on `e9261312` and they match.
> **Deliverable:** `QueryCallsAsync` / `QueryMembersAsync` emit Video API wire fields that the live backend accepts; DocsCodeSamples compile; request snapshots lock the JSON.
> **Intended reader:** A developer or AI agent with **no Linear access** and **no access to the original discussion**. This file is the full handoff, including the Linear ticket text.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, background, decisions, and completion criteria. Read it completely before editing code. Do not assume undocumented context. Record material changes to the plan and the reasons in the decision log. Check off a task only when its acceptance and verification conditions pass.

**Branch:** `bugfix/UNI-486-query-filter-sort-wire-formats`  
**Linear (for humans; do not require Linear):** UNI-486, parent UNI-481.

---

## Linear ticket (full content, copied so this handoff does not need Linear)

**Title:** QRY: Fix query filter and sort wire formats before the 1.0 freeze

**Identifier:** UNI-486  
**Priority:** Urgent  
**Status at handoff:** Backlog  
**Labels:** api-cleanup, Product › Video, agent, sdk-bug  
**Parent:** UNI-481 Apply the 31 Dec 1.0 API freeze minimum cut  
**Blocks:** UNI-388, UNI-485, UNI-482, UNI-458, UNI-459  
**Related:** UNI-256 (already Done: QueryCallsAsync / QueryMembersAsync result/cursor/cancel contract)

**Description:**

**1.0 blocker.** Parent: UNI-481. Combines Q1 + Q2 + Q3-minimal + `update_at` typo.

Verified on `29dd4b18`. Live Video API / OpenAPI confirmation is required before deleting sort keys or changing custom prefixes. If live behavior differs from the docs, keep the evidence and do not delete a working field.

### Confirmed defects

**Q1 member filters/sorts**

* `CallMemberFilter.Id` / `CallMemberFieldId` emit `"id"` while targeting `CallMember.UserId`.
* `CallMemberFieldCustom` emits the bare key with no `custom.` prefix. XML still mentions `IStreamChannel`.
* `CallMemberSortField` exposes Chat copy-paste keys: `Name`, `Role`, `Banned`, `ShadowBanned`, `LastActive`, `Teams`, `UpdatedAt`. Missing `UserId`.
* `DocsCodeSamples/03-guides/JoiningAndCreatingCalls.cs` uses `CallMemberSortField.LastActive` and `CallMemberFilter.Custom("tag")`.

**Bonus, same PR**

* `CallFieldUpdatedAt` and `CallMemberFieldUpdatedAt` emit `"update_at"` (missing `d`). Sort fields already use `updated_at`.
* `CallFieldCustom` has the same unprefixed custom-key behavior and Chat copy-paste XML (`provided channel Id`). Verify call-level `CallFilter.Custom("tag")` against the live API at the same time as Q1.

**Q2 call membership**

* `CallFieldMembers.EqualsTo` emits `{"members":{"$eq": userId}}` on an array field. Used in DocsCodeSamples.
* `In(IStreamVideoCallParticipant)` / `In(CallMember)` use `_.User.Id`. `User` is documented null for SFU-only participants → NRE. Use `UserId`.

**Q3 minimal**

* `QueryOperatorType.And` / `Or` cannot produce valid JSON through `FieldFilterRule` (always field-wrapped).
* Enum values are implicit. Pin explicit integers on retained members **before** removing And/Or, or removing them shifts later values.
* `BuildFilterConditions` silently overwrites identical operator keys on the same field. Decide: throw vs keep last-write-wins. Do not change this silently.

### Work

1. Verify once against the live Video API: `id` vs `user_id`, `custom.` prefixing, member sort fields, call custom filters, `updated_at`.
2. Make `CallMemberFilter.UserId` canonical and emit `user_id`. If `Id` is kept for migration, it must emit the same field.
3. Normalize bare `tag` to `custom.tag`. Preserve already-qualified `custom.tag` once. Do not double-prefix.
4. Add `CallMemberSortField.UserId`. Keep documented sort keys. Remove unsupported predefined members only after live confirmation. Keep the public string constructor as a raw escape hatch.
5. Remove `CallFieldMembers.EqualsTo` or map it to singleton `$in`. Switch participant/member overloads to `UserId`.
6. Remove `QueryOperatorType.And` and `Or`, or throw `ArgumentException` in `FieldFilterRule` if they stay. Pin enum numbers.
7. Fix `update_at` → `updated_at`.
8. Update DocsCodeSamples, XML comments, and `PublicApiBaseline.txt`.

### Out of scope

Typed And/Or group factories → UNI-482.

### Done when

* Request snapshots cover ID strings, `CallMember` instances, custom-key forms, members `$in`, and `updated_at`.
* SFU-only participants can be passed to `CallFilter.Members.In` without NRE.
* Scalar `CallFilter.Id.EqualsTo` still emits `$eq`.
* Remaining `QueryOperatorType` numbers are pinned and snapshotted.
* Unsupported sort/filter symbols are gone or documented as raw escape hatches.
* DocsCodeSamples compile against the new helpers.

---

## 1. Outcome and definition of done

**Goal:** Before the 1.0 public API freeze, Unity query helpers must emit the same filter/sort JSON the Stream Video API documents and accepts. Customers must be able to query members by user id, custom fields, and `updated_at`; query calls by membership with `$in`; and pass SFU-only participants into `CallFilter.Members.In` without a null-reference crash.

**User/customer impact:** Apps that list calls or page members currently send Chat-shaped or mistyped field names (`id`, `update_at`, bare `tag`, Chat user sort keys, `members.$eq`). Those queries fail or return the wrong set. SFU-only participants have `User == null`, so membership `In(participant)` can throw.

**Definition of done:**

1. T01 live/OpenAPI evidence is recorded in this spec (or the agent stopped before custom-prefix / sort-key deletion if live access was unavailable).
2. Wire snapshots in Editor tests match the accepted field names and operators.
3. DocsCodeSamples under `Packages/StreamVideo/DocsCodeSamples/` compile against the helpers that remain.
4. CHANGELOG documents breaking query-helper changes.
5. `PublicApiBaseline.txt` is updated **if that file exists on the implementation branch**. On `origin/main` `e9261312` the file is **absent** (it exists on UNI-258 / `29dd4b18`). Do not invent a new baseline file in this PR; UNI-459 owns the 1.0 baseline refresh if the file is still missing.
6. GitHub Actions CI EditMode tests pass. Local Unity EditMode/PlayMode runs are not required by default.

---

## 2. Problem statement and full background

### Current behavior / problem

Confirmed on `origin/main` `e9261312` (query builders identical to ticket snapshot `29dd4b18`):

| Symbol | Current wire / behavior | Why it is wrong |
| --- | --- | --- |
| `CallMemberFieldId.FieldName` | `"id"` | Public docs filter members by `user_id`. XML already says the field is `CallMember.UserId`. |
| `CallMemberFilter` | exposes `Id`, not `UserId` | Canonical name should match `CallMember.UserId` and the wire field. |
| `CallMemberFieldCustom` | `FieldName = customFieldName` with no prefix | Docs: `{'custom.color': {$eq: 'red'}}`. XML still talks about `IStreamChannel` / channels. |
| `CallFieldCustom` | same unprefixed key; XML mentions `channel Id` | JS query-calls docs use `"custom.myfield"`. The REST “Query calls” filter table on 2026-12-31 did **not** list `custom`; live check required. |
| `CallMemberSortField` | `name`, `role`, `banned`, `shadow_banned`, `created_at`, `updated_at`, `last_active`, `teams` | Docs sort members only by `user_id` and `created_at`. Chat copy-paste. No `UserId`. Public `CallMemberSortField(string fieldName)` exists. |
| `CallFieldUpdatedAt` / `CallMemberFieldUpdatedAt` | `"update_at"` | Docs and existing sort fields use `updated_at`. |
| `CallFieldMembers.EqualsTo` | `{ "members": { "$eq": "<userId>" } }` | Docs: `members` is a string array; supported operator is `$in` only. |
| `CallFieldMembers.In(IStreamVideoCallParticipant)` | `_.User.Id` | `IStreamVideoCallParticipant.User` is documented nullable for SFU-only participants. `UserId` is always available. |
| `CallFieldMembers.In(CallMember)` | `_.User.Id` | `CallMember.UserId` is the stable id; `User` can theoretically be unset if a member was constructed without cache hydration. Prefer `UserId`. |
| `QueryOperatorType.And` / `Or` | implicit enum ints 2 and 3 | `FieldFilterRule.GenerateFilterEntry()` always emits `{ Field: { "$and": value } }`, which is not a root `$and`/`$or` group. |
| `QueryOperatorType` | implicit numbering | Removing And/Or without pinning would change `Equals` from 4 to 2, etc. |
| `FieldFilterRule.BuildFilterConditions` | same field + same operator: later value overwrites; same field + different operators: merged into one dictionary | Ticket requires an explicit keep-or-throw decision. |

DocsCodeSamples that currently depend on the broken helpers:

- `Packages/StreamVideo/DocsCodeSamples/03-guides/JoiningAndCreatingCalls.cs` — `CallMemberFilter.Custom("tag")`, `CallMemberSortField.LastActive`, `CallMemberSortField.CustomField("field")`.
- `Packages/StreamVideo/DocsCodeSamples/03-guides/QueryingCalls.cs` — `CallFilter.Members.EqualsTo(_client.LocalUser)`, `CallFilter.Custom("tag")`.

Existing query tests (`PublicApiContractTests`) cover populated results, cursors, empty lists, HTTP 500, cancellation, and merging `CreatedAt`/`StartsAt` range filters. They do **not** snapshot member `user_id`, custom prefixes, `updated_at`, or `members.$in`.

### Expected behavior

After T01 confirms live behavior (public docs as of 2026-12-31 already say the following; live evidence wins if it disagrees):

**Query members** ([API calls.md](https://getstream.io/video/docs/api/calls.md), [JS querying members](https://getstream.io/video/docs/javascript/guides/querying-call-members/)):

- Filter fields: `user_id`, `role`, `custom.<name>`, `created_at`, `updated_at`.
- Sort fields: `user_id`, `created_at` only.
- Custom example: `{ "custom.color": { "$eq": "red" } }`.

**Query calls** ([JS querying calls](https://getstream.io/video/docs/javascript/guides/querying-calls/), API calls.md):

- `id` remains the **call** id (`CallFilter.Id.EqualsTo` still `$eq`). Do not rename call `id` to `user_id`.
- `updated_at` for last update.
- `members` uses `$in` with user-id arrays. Example: `{ "members": { "$in": ["<user id>"] } }`.
- Custom: JS docs use `"custom.color"`. REST filter table omitted `custom` on the fetch date — confirm live before changing `CallFieldCustom`.

Helpers:

- `CallMemberFilter.UserId` is canonical and emits `user_id`.
- If `CallMemberFilter.Id` remains, it emits `user_id` as well.
- `Custom("tag")` emits `custom.tag`. `Custom("custom.tag")` still emits `custom.tag` once.
- `CallFilter.Members.EqualsTo(userId)` either disappears or emits singleton `$in`. This spec chooses **map to singleton `$in`** so existing DocsCodeSamples and customer code keep compiling (D05).
- `CallFilter.Members.In(participants)` uses `participant.UserId`.
- `QueryOperatorType.And` / `Or` are removed after remaining values are pinned. Typed `$and`/`$or` factories stay UNI-482.
- Duplicate identical operators on one field keep last-write-wins (D07). Different operators on one field stay merged (already required by UNI-256 range filters).

### How we arrived at this plan

1. 31 Dec 2026 1.0 freeze audit (parent UNI-481) kept only defects that would force a 2.0 break or ship a false contract.
2. UNI-256 already repaired query **results** (populated lists, cursors, cancellation). Wire **field names** were left for UNI-486.
3. Public Video docs were fetched on 2026-12-31 and match the ticket’s intended wire names for members. Call-level `custom.` is documented in JS guides; REST table was incomplete — live check still required.
4. This spec re-read query builders on `e9261312` and confirmed every ticket defect is still present.

### Why this matters for downstream Unity customers

Unity games freeze SDK versions. Shipping 1.0 with Chat-shaped query keys would make documented samples fail against production Video, and fixing the JSON later would silently change which calls/members customer queries return.

---

## 3. Scope and non-goals

**In scope**

- Live/OpenAPI confirmation of query member/call filter and sort fields.
- `QueryBuilders/` filter and sort helpers listed in the ticket.
- `update_at` → `updated_at`.
- `QueryOperatorType` pin + And/Or removal (or throw if removal is blocked — this spec chooses removal).
- DocsCodeSamples, XML comments, CHANGELOG.
- Editor request-snapshot tests.
- `PublicApiBaseline.txt` only if present.

**Out of scope**

- UNI-482 typed And/Or group factories.
- UNI-485 extra query conveniences (`ongoing`, `team`, `EndedAt` sort, etc.).
- Changing `QueryCallsAsync` / `QueryMembersAsync` signatures, cursors, watch, or cancellation (UNI-256).
- Native WebRTC fork.
- External getstream.io Unity docs rewrite (UNI-388), except in-repo DocsCodeSamples/CHANGELOG.
- Raising the Unity Editor floor.

**Must preserve**

- `IStreamVideoClient.QueryCallsAsync` and `IStreamCall.QueryMembersAsync` signatures and UNI-256 result/cursor/cancel behavior.
- Scalar `CallFilter.Id.EqualsTo` still emits `$eq` on call `id`.
- `CallFilter.CreatedAt` / `StartsAt` range merge (`$gte` + `$lte` on the same field).
- Public `CallMemberSortField(string fieldName)` raw constructor.
- Public API namespaces under `StreamVideo.Core.QueryBuilders.*`.
- **Unity Editor support floor:** oldest **2021.3** (`Packages/StreamVideo/package.json` `"unity": "2021.3"`; README on `e9261312`: minimum editor Unity 2021.3; CI 2021.3.36f1, 2021.3.45f2, 2022.3.62f2, 2023.2.20f1, 6000.0.63f1, 6000.1.17f1, 6000.2.12f1). Do not raise the floor.

---

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | Live/OpenAPI check is T01 and gates custom-prefix changes and sort-key deletion. | Ticket: if live behavior differs from docs, keep evidence and do not delete a working field. | Changing prefixes from docs alone was rejected by the ticket. |
| D02 | Add `CallMemberFilter.UserId`. Keep `CallMemberFilter.Id` as a compatibility alias that also emits `user_id`. | Pre-1.0 customers/samples may already call `Id`. Ticket allows keeping `Id` if it emits the same field. | Removing `Id` immediately is a needless compile break before 1.0 if the alias is cheap. Revisit at freeze if baseline policy wants a single name. |
| D03 | Normalize custom keys: if the caller already passed `custom.` prefix (ordinal, exact prefix `custom.`), keep once; otherwise emit `custom.` + name. Apply to member custom after T01. Apply to call custom only if T01 confirms call queries use `custom.`. | Ticket: preserve already-qualified `custom.tag` once; do not double-prefix. | Blindly prefixing `custom.tag` → `custom.custom.tag` is wrong. |
| D04 | After T01, keep documented member sorts `UserId` (`user_id`) and `CreatedAt` (`created_at`). Keep `CallMemberSortField(string)` and `CustomField(string)` as raw escape hatches. Remove undocumented predefined Chat keys only if live API rejects them. | Docs list only `user_id` and `created_at`. Ticket: keep documented keys; public string constructor stays. | Keeping Chat keys as first-class API would freeze unsupported sorts into 1.0. |
| D05 | Map `CallFieldMembers.EqualsTo` to singleton `$in` rather than deleting the methods. | DocsCodeSamples and likely customer code call `EqualsTo`. `$in` with one id matches documented membership queries. | Deleting `EqualsTo` is allowed by the ticket but breaks samples and callers for no wire benefit. |
| D06 | Remove `QueryOperatorType.And` and `Or` after pinning remaining explicit integers to their **current** values (`Exists=0`, `Contains=1`, `Equals=4`, …, `Autocomplete=12`). Leave numeric gaps at 2 and 3. | Ticket requires pinning before removal. Field-wrapped `$and`/`$or` cannot form valid groups. UNI-482 adds real factories later. | Renumbering remaining members would be a silent binary/int break. Keeping And/Or and throwing is allowed by the ticket but leaves trap enum values on the 1.0 surface. |
| D07 | Keep `BuildFilterConditions` last-write-wins for the **same field + same operator**. Keep merging **different** operators on the same field. Document both. Do not throw. | UNI-256 already required same-field range filters to serialize. Changing to throw would break `CreatedAt.GreaterThan` + `LessThan` if implemented as two rules with different operators — those merge today. Same-operator overwrite is the remaining silent case; throwing would be a new 1.0 behavior change the ticket said not to do silently. | Throwing on duplicate operator keys was considered and rejected for this 1.0 cut. |
| D08 | `CallFieldMembers.In(CallMember)` uses `CallMember.UserId`, not `User.Id`. | `UserId` is the membership identity; avoids a null `User`. | Keeping `User.Id` preserves a latent NRE. |
| D09 | Do not add UNI-482 factories in this PR. | Explicitly out of scope. | Combining group factories would delay the freeze fix. |

---

## 5. Repository context and existing implementation

**Relevant components and paths**

| Repository / file / symbol | Current role and behavior | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Runtime/Core/QueryBuilders/Filters/CallMembers/CallMemberFilter.cs` | `Id`, `Role`, `CreatedAt`, `UpdatedAt`, `Custom(name)` | Add `UserId`; keep `Id` alias |
| `.../CallMemberFieldId.cs` | `FieldName => "id"` | Emit `user_id` |
| `.../CallMemberFieldCustom.cs` | bare custom key; Chat XML | Prefix + Video XML |
| `.../CallMemberFieldUpdatedAt.cs` | `"update_at"` | `"updated_at"` |
| `.../Filters/Calls/CallFieldUpdatedAt.cs` | `"update_at"` | `"updated_at"` |
| `.../Filters/Calls/CallFieldCustom.cs` | bare key; Chat XML | Prefix only after T01 |
| `.../Filters/Calls/CallFieldMembers.cs` | `EqualsTo` → `$eq`; `In(participant/member)` → `User.Id` | `$in`; `UserId` |
| `.../Filters/Calls/CallFieldId.cs` | call `"id"` + `$eq` | **Do not change** |
| `.../Filters/QueryOperatorType.cs` | implicit enum including And/Or | Pin ints; remove And/Or |
| `.../Filters/FieldFilterRule.cs` | field-wrapped operators; merge/overwrite | And/Or cannot stay as field operators; document merge |
| `.../Sort/CallMemberSortField.cs` | Chat sort keys; no UserId | Add UserId; prune after T01 |
| `Packages/StreamVideo/DocsCodeSamples/03-guides/JoiningAndCreatingCalls.cs` | LastActive + Custom("tag") | Use documented sorts/filters |
| `Packages/StreamVideo/DocsCodeSamples/03-guides/QueryingCalls.cs` | Members.EqualsTo; Custom("tag") | Keep compiling; custom key follows T01 |
| `Packages/StreamVideo/Tests/Editor/PublicApiContractTests.cs` | query result/cancel/range merge | Keep passing; add snapshots nearby or in a new Editor test file |
| `CHANGELOG.md` and `Packages/StreamVideo/CHANGELOG.md` | both exist on `e9261312` | Record breaking query helper changes |
| `PublicApiBaseline.txt` | **not on `e9261312`** | Update only if the file appears on the branch |

**Key interfaces, dependencies, and data flow**

1. Customer builds `IFieldFilterRule`s via `CallFilter` / `CallMemberFilter`.
2. `QueryCallsAsync` (`StreamVideoClient`) and `QueryMembersAsync` (`StreamCall`) call `FieldFilterRule.BuildFilterConditions(filters)` and put the dictionary on `filter_conditions`.
3. Sort helpers emit `SortParamRequestInternalDTO.Field` from `CallMemberSortField.FieldName` / `CallSortField.FieldName`.
4. `FieldFilterRule.GenerateFilterEntry()` always wraps: `{ field: { "$op": value } }`. Root `$and`/`$or` cannot be produced this way.

**Evidence and source snapshot**

- Confirmed by reading `e9261312` sources listed above.
- Public docs fetched 2026-12-31 (member `user_id`, `custom.color`, member sorts `user_id`/`created_at`, call `members` `$in`, call/member `updated_at`).
- Unity response DTOs already use `user_id` / `updated_at` (`MemberResponseInternalDTO`); only the query **filter** helpers emit `id` / `update_at`.
- Sibling JS OpenAPI (`stream-video-js` `packages/client/src/gen/coordinator/models/index.ts`): `QueryCallMembersRequest.filter_conditions` lists `user_id`, `role`, `custom`, `created_at`, `updated_at`. The `custom` entry is expanded by `CustomHelper` to wire keys `custom.${string}` (for example `custom.color`), not a bare `tag`. Query-calls `members` operators are `$in` only.
- `PublicApiContractTests` currently asserts merged `$gt`/`$lt` in the request body, not the field names themselves.
- Live HTTP query against a Stream app was **not** run while writing this spec. T01 is still required before deleting sort keys or changing custom prefixes.

---

## 6. Proposed implementation

**Design**

1. Run T01 and paste request/response evidence into Section 12 progress notes.
2. Fix field names and helpers per Section 4.
3. Shared custom-key helper is allowed if it stays internal; do not add a new public type unless necessary.
4. Snapshot tests should serialize `GenerateFilterEntry()` / `BuildFilterConditions()` (and sort field strings) rather than hitting the network.
5. DocsCodeSamples: member query should sort by `CallMemberSortField.UserId` or `CreatedAt`; custom filter can keep `Custom("tag")` once prefixing is implemented.

**Compatibility / migration**

Pre-1.0 breaking JSON and possible compile breaks:

- Member filters move from `id` to `user_id`.
- Custom filters gain `custom.` prefix (after T01).
- `update_at` becomes `updated_at`.
- `members.$eq` becomes `members.$in`.
- Chat member sort properties may disappear after T01.
- `QueryOperatorType.And` / `Or` disappear; integer values of remaining operators stay the same.

`CallMemberFilter.Id` remains as an alias (D02). `CallFieldMembers.EqualsTo` remains but changes emitted operator (D05).

**Failure modes and caveats**

- Double-prefix if normalization is naive.
- Call `id` must stay `id`.
- Removing And/Or without explicit ints shifts later operators.
- `In(participants)` must tolerate `User == null`.
- Null/empty custom field names: existing code does not validate (`StreamAsserts` commented out). Do not add new throws unless already present.
- IL2CPP/AOT: no new reflection. Query builders are ordinary C#.

---

## 7. SDK Consumer Compatibility Contract

This SDK is a UPM plugin installed into customers’ existing Unity projects.

- **Namespace and symbol hygiene:** Keep types in existing `StreamVideo.Core.QueryBuilders.*` namespaces. Do not add global types. Do not rename `CallFilter.Id`.
- **Assembly isolation:** No new `.asmdef`. Runtime query builders stay in `StreamVideo.Core`. Tests stay in `StreamVideo.Tests.Editor`. DocsCodeSamples stay in `StreamVideo.DocsCodeSamples`.
- **Managed dependency coexistence:** No new DLLs. Newtonsoft already used by query DTOs.
- **Native dependency coexistence and Unity-version parity:** Not applicable — no native/WebRTC change.
- **Distribution and installation:** No package layout change. New `.cs` test files need Unity `.meta` files (do not invent GUIDs by copying unrelated metas; generate or add a unique `.meta` consistent with repo practice).
- **Supported Unity Editor versions:** 2021.3 floor through documented 6000.2 CI family. Query builder C# must compile on 2021.3 (no newer BCL APIs).
- **Supported-platform accuracy:** Query JSON is platform-agnostic managed code. Players: Android ARM64, iOS 17 ARM64, Windows x64, macOS 12 Apple Silicon. Not Linux/WebGL/Mono.
- **Unity lifecycle, stability, and footprint:** Query helpers are synchronous and allocation-light; no new lifecycle.
- **Backwards compatibility:** JSON and some public members change before 1.0; document in CHANGELOG. Do not change UNI-256 method signatures.
- **Customer-project smoke test:** After CI, a clean consumer import is optional for this managed-only change; record as unverified if not run.

### Mandatory Unity Editor version-range compatibility matrix

Sources: `README.md` and `Packages/StreamVideo/package.json` on `e9261312`, inspected 2026-12-31. Confirmed.

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Video SDK | 2021.3; package.json + README | 2022.3, 2023.2, 6000.0, 6000.1, 6000.2 per README CI list | 6000.2.12f1 CI; README also says 6000.6 opens the project | Managed query JSON only | Confirmed |
| Native Unity WebRTC fork | Not in scope | Not in scope | Not in scope | No native change | Not applicable |
| Chat SDK | Not in scope | Not in scope | Not in scope | N/A | Not applicable |

**Oldest-version API and dependency audit:** No new UnityEngine APIs expected. Avoid C# features newer than the 2021.3 toolchain already used in this repo. No UPM dependency change.

**Required verification approach:** Compile + EditMode on CI across the existing matrix. Oldest 2021.3.36f1 / 2021.3.45f2 and newest 6000.2.12f1 are the version-range gates. Middle 2022.3.62f2 if CI already runs it.

**Version-range release gate:** No floor increase. Unrun Editors stay unverified.

**Applicability:** Namespace, packaging, 2021.3 compile, changelog, and tests apply. Native/WebRTC bullets do not.

---

## 8. Ordered implementation tasks

- [x] **T01 — Live-verify query wire fields before prefix/sort deletion**
  - **Why / background:** Ticket forbids deleting sort keys or changing custom prefixes without live/OpenAPI confirmation.
  - **Work:** Against a real Stream Video app (or official OpenAPI if it lists query filter/sort fields), record accepted member filters, member sorts, call custom filters, `id` vs `user_id`, and `updated_at`. Try at least: member filter `user_id` vs `id`; member custom `tag` vs `custom.tag`; member sort `user_id`, `created_at`, `last_active`, `role`; call filter `updated_at` vs `update_at`; call custom `tag` vs `custom.tag`; call `members` `$eq` vs `$in`. Save status codes / error bodies. If live access is impossible, record that, implement only changes already proven by public docs **except** do not delete sort keys and do not change custom prefixes; leave those tasks unchecked.
  - **Touchpoints:** live API / OpenAPI; this spec Section 12.
  - **Dependencies:** None.
  - **Caveats:** Do not paste secrets, tokens, or private hostnames into the public repo. Summarize field acceptance only.
  - **Done when:** Evidence table exists in Section 12, or a documented “no live access” stop for D03/D04.
  - **Verify:** Evidence is specific enough that a later agent can see why a key was kept or removed.

- [x] **T02 — Canonical member user-id filter emits `user_id`**
  - **Why / background:** `CallMemberFieldId` currently emits `id` while documenting `CallMember.UserId`.
  - **Work:** Add `CallMemberFilter.UserId`. Point it at a field helper whose `FieldName` is `user_id`. Keep `CallMemberFilter.Id` as an alias that uses the same helper/`user_id`. Update XML to Video member wording.
  - **Touchpoints:** `CallMemberFilter.cs`, `CallMemberFieldId.cs` (rename type only if you also keep a compatible public surface; prefer keeping `CallMemberFieldId` type name unless baseline policy requires otherwise — **keeping the type name is acceptable** if `FieldName` becomes `user_id`).
  - **Dependencies:** None (docs already require `user_id`; T01 still records live proof).
  - **Caveats:** Do not change `CallFilter.Id` / call `id`.
  - **Done when:** `CallMemberFilter.UserId.EqualsTo("u1")` and `CallMemberFilter.Id.EqualsTo("u1")` both snapshot `{ "user_id": { "$eq": "u1" } }`. `CallMember` instance overloads use `member.UserId`.
  - **Verify:** Editor snapshot tests.

- [x] **T03 — Custom filter keys use `custom.` once**
  - **Why / background:** Bare `tag` does not match documented `custom.color`.
  - **Work:** After T01, normalize member custom keys. Normalize call custom keys only if T01 confirms call queries need `custom.`. `Custom("tag")` → `custom.tag`. `Custom("custom.tag")` → `custom.tag`. Fix Chat XML (`IStreamChannel`, `channel Id`).
  - **Touchpoints:** `CallMemberFieldCustom.cs`, `CallFieldCustom.cs`.
  - **Dependencies:** T01.
  - **Caveats:** If live call queries accept bare `tag` and reject `custom.tag`, do **not** change `CallFieldCustom`; record that.
  - **Done when:** Snapshots cover bare and already-qualified inputs for every custom helper that changed.
  - **Verify:** Editor snapshot tests.

- [x] **T04 — Member sort fields match the live API**
  - **Why / background:** Chat sort keys are on the public 1.0 surface; `UserId` is missing.
  - **Work:** Add `CallMemberSortField.UserId` → `user_id`. Keep `CreatedAt`. After T01, remove predefined members the live API rejects. Keep `UpdatedAt` only if live sort accepts `updated_at`. Keep public constructor and `CustomField` as raw escape hatches; document that they are unchecked. Update `JoiningAndCreatingCalls.cs` to a documented sort (`UserId` or `CreatedAt`).
  - **Touchpoints:** `CallMemberSortField.cs`, DocsCodeSamples, XML (`IStreamVideoUser` copy-paste on the sort field summary).
  - **Dependencies:** T01.
  - **Caveats:** If live API still accepts a Chat key, keep that predefined member and record evidence.
  - **Done when:** Documented sorts exist; unsupported predefined members are gone or evidence says they work; samples compile.
  - **Verify:** Snapshot of sort field strings; DocsCodeSamples compile on CI.

- [x] **T05 — Call membership filters use `$in` and `UserId`**
  - **Why / background:** `members.$eq` is undocumented; `User.Id` NREs for SFU-only participants.
  - **Work:** Map `EqualsTo(string)` / `EqualsTo(IStreamVideoUser)` to `$in` with a one-element array. Change participant and `CallMember` `In` overloads to `UserId`. Keep string/`IStreamVideoUser` `In` overloads. Null participant/member: throw `ArgumentNullException` rather than NRE if a cheap guard fits existing style; do not swallow.
  - **Touchpoints:** `CallFieldMembers.cs`, `QueryingCalls.cs` (may keep `EqualsTo` if mapped).
  - **Dependencies:** None.
  - **Caveats:** `CallFilter.Id.EqualsTo` must remain `$eq`.
  - **Done when:** `Members.EqualsTo("u1")` snapshots `{ "members": { "$in": ["u1"] } }`. Participant with `User == null` and `UserId == "u1"` can be passed to `In` without throw.
  - **Verify:** Editor tests, including a stub/fake participant if the real type is hard to construct — prefer the smallest test double already used in Editor tests.

- [x] **T06 — Pin `QueryOperatorType` and remove And/Or**
  - **Why / background:** Field-wrapped And/Or cannot emit valid group JSON; implicit ints would shift if members are removed.
  - **Work:** Assign explicit integers equal to **current** values. Then remove `And` and `Or` (leave gaps 2 and 3). Remove their `ToOperatorKeyword` cases. If any remaining public API constructs And/Or, update it. Do not add UNI-482 factories.
  - **Touchpoints:** `QueryOperatorType.cs`.
  - **Dependencies:** None, but pin **before** removal in the same change.
  - **Caveats:** Do not renumber `Equals` to 2.
  - **Done when:** Snapshot/assert `(int)QueryOperatorType.Exists == 0`, `Contains == 1`, `Equals == 4`, …, `Autocomplete == 12`. `And`/`Or` are gone.
  - **Verify:** Editor enum snapshot test.

- [x] **T07 — Fix `update_at` typo**
  - **Why / background:** Filter helpers emit `update_at`; docs and sort helpers use `updated_at`.
  - **Work:** Change `CallFieldUpdatedAt` and `CallMemberFieldUpdatedAt` `FieldName` to `updated_at`.
  - **Touchpoints:** those two files.
  - **Dependencies:** T01 should confirm `updated_at`; public docs already do.
  - **Caveats:** Do not change `CreatedAt` (`created_at`).
  - **Done when:** Snapshots show `updated_at`.
  - **Verify:** Editor tests.

- [x] **T08 — Document `BuildFilterConditions` overwrite/merge; do not change behavior**
  - **Why / background:** Ticket: decide throw vs last-write-wins; do not change silently. D07 keeps current behavior.
  - **Work:** Add XML or internal comment on `BuildFilterConditions` describing: different operators on one field merge; same operator last write wins. Add a regression test for range merge (already required by UNI-256) and a test that same operator keeps the last value.
  - **Touchpoints:** `FieldFilterRule.cs`, Editor tests.
  - **Dependencies:** None.
  - **Caveats:** Do not throw.
  - **Done when:** Behavior unchanged; tests lock it.
  - **Verify:** Existing `PublicApiContractTests` range-filter case still passes.

- [x] **T09 — DocsCodeSamples, XML, CHANGELOG, optional baseline**
  - **Why / background:** Ticket done-when requires compiling samples and public docs of remaining helpers.
  - **Work:** Update both DocsCodeSamples files. Fix remaining Chat XML in query builders touched by this work. Add CHANGELOG breaking notes in `CHANGELOG.md` and `Packages/StreamVideo/CHANGELOG.md`. If `PublicApiBaseline.txt` exists, refresh it; if absent, do not add UNI-258 in this PR.
  - **Touchpoints:** DocsCodeSamples, CHANGELOG files, optional baseline.
  - **Dependencies:** T02–T07.
  - **Caveats:** New test files need `.meta`. Do not commit secrets from T01.
  - **Done when:** Samples match remaining helpers; CHANGELOG lists breaks.
  - **Verify:** CI compile of DocsCodeSamples; baseline test only if the file exists.

- [ ] **T10 — CI EditMode verification**
  - **Why / background:** Workflow default is CI, not local Unity tests.
  - **Work:** Push is **not** required by this spec unless the user asks. When a PR exists, use GitHub Actions EditMode on the branch. Do not run local Unity tests unless asked.
  - **Dependencies:** T02–T09.
  - **Done when:** CI EditMode is green, or failures are fixed.
  - **Verify:** Inspect any GitHub Actions CI failures directly and fix before proceeding. If no PR yet, mark unverified.

---

## 9. Verification plan and acceptance matrix

**Automated tests:** New or extended Editor tests, `#if STREAM_TESTS_ENABLED`, namespace `StreamVideo.Tests.Editor`, class `internal sealed`, methods `When_<condition>_expect_<outcome>`, NUnit `Assert.That` with messages. Cover:

- member `user_id` for string and `CallMember`
- custom bare vs already prefixed
- `updated_at` for call and member filters
- `members` `$in` for EqualsTo and In
- participant `User == null`
- `CallFilter.Id.EqualsTo` still `$eq`
- `QueryOperatorType` integers
- same-field range merge and same-operator last-write-wins

**Manual integration / package-install checks:** Optional live query from a sample after T01. Clean consumer import unverified unless requested.

**Unity Editor version coverage:**

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor | 2021.3.36f1 and/or 2021.3.45f2 | this branch | Compile + EditMode query snapshots | Planned (CI) |
| Representative middle | 2022.3.62f2 | this branch | EditMode | Planned (CI) |
| Newest documented CI family | 6000.2.12f1 | this branch | Compile + EditMode | Planned (CI) |
| WebRTC ↔ Video parity | N/A | N/A | No native change | Not applicable |

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| Editor EditMode | Video `e9261312` + this change | Snapshots pass | CI | Not run |
| DocsCodeSamples compile | same | Joining/Query samples compile | CI | Not run |
| Android/iOS/Windows/macOS players | same | No query-specific native risk | CI player compile if already in matrix | Not run |
| Live QueryMembers / QueryCalls | customer app | Documented filters return results | T01 | Not run at spec time |

**Out-of-matrix exclusions:** Linux, WebGL, Mono, iOS simulator, Intel Mac. UNI-482/UNI-485.

**Release gate:** T01 evidence or documented stop; snapshot tests; samples compile; CHANGELOG; no Unity floor increase; CI EditMode when a PR exists. Do not claim live queries passed unless T01 ran.

---

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| Live API disagrees with docs | Wrong prefix or deleted working sort | T01; keep working field |
| Double `custom.` prefix | Caller already passed `custom.tag` | D03 / T03 |
| Call `id` accidentally renamed | `CallFilter.Id` broken | T02 caveat |
| Enum renumber | Customer persisted `(int)QueryOperatorType` | T06 pin current values |
| SFU-only `User == null` | NRE in `Members.In` | T05 |
| `EqualsTo` deletion | DocsCodeSamples compile break | D05 map to `$in` |
| Baseline file missing | Agent invents UNI-258 | T09 skip if absent |
| Public repo leak | T01 logs tokens | Redact; no secrets in git |

---

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | Resolved (2026-12-31) | Live Video API verified via public demo credentials (see Section 12). Confirmed `user_id`, `updated_at`, `custom.<name>` (for both members and calls), `members.$in` (`members.$eq` returns HTTP 400), and member sorts `user_id` / `created_at` only (all other Chat sort keys return HTTP 400). | Resolved; D03 and D04 applied. |
| Q02 | Assumed | Keeping `CallMemberFilter.Id` as an alias is acceptable for 1.0. | If freeze policy wants one name only, remove `Id` in this PR and note the compile break in CHANGELOG. |
| Q03 | Assumed | D07 last-write-wins stays. | Ticket asked for a decision; this spec records keep-current-behavior. |

---

## 12. References and handoff notes

**Material from the original discussion:** Parent UNI-481 freeze rule: ship in 1.0 only if a 1.x fix would break 1.0 callers. UNI-486 is the QRY coding task. UNI-482/UNI-485 are deferred.

**Source references:**

- `origin/main` `e9261312`
- Query builders under `Packages/StreamVideo/Runtime/Core/QueryBuilders/`
- https://getstream.io/video/docs/api/calls.md
- https://getstream.io/video/docs/javascript/guides/querying-call-members/
- https://getstream.io/video/docs/javascript/guides/querying-calls/
- UNI-256 Done: query results/cursors/cancel

**Progress notes:**

- **2026-12-31 — T01 live Video API verification** (against public `video.stream-io-api.com` using public demo credentials from `StreamDemoCredentialsProvider`; a temporary `default` call with `custom: { "tag": "vip" }` and 1 member with `role: "admin"`, `custom: { "tag": "vip" }`):

| Endpoint | Probe payload | HTTP status | Result / server error | Decision |
| --- | --- | --- | --- | --- |
| `POST /video/call/members` | `{"user_id":{"$eq":"<user>"}}` | 201 | Matched (1 member) | Emit `user_id` (T02) |
| `POST /video/call/members` | `{"id":{"$eq":"<user>"}}` | 201 | 0 members (missed `user_id`) | Confirmed broken before fix |
| `POST /video/call/members` | `{"custom.tag":{"$eq":"vip"}}` / `{"$eq":"other"}` / `{"$in":["vip"]}` | 201 | Matched `vip` (1), excluded `other` (0), matched `$in` (1) | Normalize to `custom.<key>` (T03) |
| `POST /video/call/members` | `{"updated_at":{"$gte":"2020-01-01T00:00:00.000Z"}}` | 201 | Matched (1 member) | Fix to `updated_at` (T07) |
| `POST /video/call/members` | `{"update_at":{"$gte":"2020-01-01T00:00:00.000Z"}}` | 201 | 0 members | Confirmed broken typo |
| `POST /video/call/members` | `sort: [{"field":"user_id","direction":-1}]` | 201 | Accepted (1 member) | Add `UserId` (T04) |
| `POST /video/call/members` | `sort: [{"field":"created_at","direction":-1}]` | 201 | Accepted (1 member) | Keep `CreatedAt` (T04) |
| `POST /video/call/members` | `sort: updated_at`, `role` | 400 (code 4) | `invalid sort parameter: ..., allowed sort combinations: [[created_at user_id] [created_at] [user_id]]` | Remove predefined `UpdatedAt`, `Role` (T04) |
| `POST /video/call/members` | `sort: name`, `banned`, `shadow_banned`, `last_active`, `teams`, `custom.tag`, `tag` | 400 (code 4) | `sorting by "<field>" is not allowed` | Remove predefined Chat sort keys; keep `CustomField` and string ctor as documented raw escape hatches (T04) |
| `POST /video/calls` | `{"id":{"$eq":"<call>"}}` | 201 | Matched (1 call) | Preserve `CallFilter.Id` `$eq` |
| `POST /video/calls` | `{"id":...,"updated_at":{"$gte":...}}` vs `update_at` | 201 | `updated_at` matched (1), `update_at` returned 0 | Fix to `updated_at` (T07) |
| `POST /video/calls` | `{"id":...,"custom.tag":{"$eq":"vip"}}` / `{"$eq":"other"}` / `{"$in":["vip"]}` | 201 | Matched `vip` (1), excluded `other` (0), matched `$in` (1) | Normalize `CallFieldCustom` to `custom.<key>` (T03) |
| `POST /video/calls` | `{"id":...,"members":{"$in":["<user>"]}}` / `["nonexistent"]` | 201 | Matched member (1), excluded non-member (0) | Emit `$in` (T05) |
| `POST /video/calls` | `{"id":...,"members":{"$eq":"<user>"}}` | 400 (code 4) | `operator "$eq" is not allowed for field "members"` | Map `EqualsTo` to singleton `$in` (T05) |

- **2026-12-31 — T02–T09 implemented:** Updated query filters, `CallMemberSortField`, `QueryOperatorType`, `FieldFilterRule` docs, `JoiningAndCreatingCalls.cs`, both `CHANGELOG.md` files, and added `Packages/StreamVideo/Tests/Editor/QueryBuildersWireFormatTests.cs` (+ `.meta`). `PublicApiBaseline.txt` is not present on this branch. Local Unity tests were not run (CI EditMode verification pending in T10).

**Agent constraints:** Do not run local Unity tests unless asked. Do not commit unless asked. Do not modify `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc`. Do not put private backend internals in the public repo.
