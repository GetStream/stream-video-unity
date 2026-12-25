---
name: stream-generate-spec
description: Turn a long conversation, investigation, or agreed plan into a self-contained, implementation-ready Markdown development spec with preserved reasoning, decisions, caveats, ordered checkbox tasks, and verifiable acceptance criteria. Especially for GetStream's Unity Video SDK, Unity Chat SDK, and the native WebRTC fork. Use when asked to generate a spec, capture full context, hand off work, or turn a discussion into an actionable task checklist. Do not implement the feature.
---

# Stream Generate Spec

Create a **handoff artifact**, not a summary of the conversation. The reader may be a developer or an AI agent with **no access to this conversation**, no knowledge of the investigation, and no implicit understanding of why decisions were made.

The objective is to preserve **100% of the available implementation-relevant context**: problem, motivation, evidence, conclusions, agreed decisions, rejected approaches, implementation details, hidden dependencies, customer impact, caveats, and unresolved questions. Do not reproduce irrelevant conversational filler. Never claim to capture context that was not actually available.

## Output contract

1. Write **one real Markdown file**, using the complete structure in [`references/spec-template.md`](references/spec-template.md). Read that template before writing. Its SDK compatibility contract must appear **in the generated spec**, not only in this skill: the implementation agent may receive only the spec.
2. Default destination: `docs/specs/YYYY-MM-DD-<descriptive-kebab-case-name>.md` at the active repository root. Prefer an existing repository spec convention or an explicitly requested location. Keep planning files outside distributed Unity `Assets/`, `Packages/`, package samples, and native binaries. Never replace an existing spec silently; if continuing a spec, update it deliberately and preserve progress.
3. Output plain Markdown with **stable task IDs** (`T01`, `T02`, ...), `- [ ]` checkboxes, dependencies, concrete instructions, and testable completion criteria. Avoid vague tasks such as "fix bugs" or "make it cross-platform."
4. **Specification only.** Do not implement, refactor, run destructive commands, commit, or change runtime code unless separately requested. Read-only inspection and safe discovery commands are allowed to ground the spec.
5. If no writable workspace is available, return the entire spec as copyable Markdown and explicitly state that no file was written. Never claim a file exists without creating it.
6. Before committing a spec to a **public** repository, redact credentials, access tokens, customer data, security-sensitive information, unpublished business details, and private conversation content. Preserve technical context without exposing secrets. If redaction would destroy critical context, recommend a private handoff artifact and mark the public spec incomplete.

## Workflow

### 1. Reconstruct the discussion before designing tasks

Review the entire accessible conversation and any supplied notes, issue descriptions, logs, code, screenshots, or previous specs. Extract and distinguish:

- **Problem and motivation:** observed vs expected behavior, impact on end users and integrating customers, symptoms, reproduction, examples, desired outcome.
- **Investigation:** causes considered, evidence, experiments and outcomes, existing implementation and constraints, links and exact file/code references.
- **Decisions:** explicit agreements and their reasoning, chosen design, rejected alternatives and *why*, tradeoffs, intentional compromises.
- **Requirements:** functionality, nonfunctional behavior, API shape, backward compatibility, platform/build requirements, performance, security, packaging, documentation, tests.
- **Caveats:** edge cases, lifecycle/threading issues, failure modes, dependencies on other work, limitations, migration and breaking-change risks.
- **Unfinished business:** assumptions, competing interpretations, unanswered questions, blocked decisions, proposals that were *not* accepted.

Use the **latest explicit decision** when the discussion changes direction, but retain superseded choices when their rejection explains the design. Distinguish a user decision from an agent suggestion. Do not upgrade a tentative idea into a requirement.

### 2. Identify the actual repository and source-of-truth snapshot

The work usually concerns one or more of these independent codebases:

| Codebase | Source | Distribution consideration |
| --- | --- | --- |
| Stream Video for Unity | `https://github.com/GetStream/stream-video-unity` | Unity Package Manager package, typically under `Packages/StreamVideo` |
| Stream Chat for Unity | `https://github.com/GetStream/stream-chat-unity` | SDK distributed as a `.unitypackage` imported into the customer's `Assets/` |
| Stream's modified Unity WebRTC native package | Locate the actual fork from the workspace, dependency metadata, or discussion; **do not invent its repository URL** | Native, per-platform dependencies consumed by Video |

When files are available, inspect only what is relevant: repository `README.md`, package metadata, changelog, `.asmdef` files, plugin importer settings, `.meta` files, relevant runtime/editor source, test layout, CI/platform matrix, sample code, and references to the WebRTC fork. Record exact paths and the branch/commit/version inspected when available.

**Verify the complete documented Unity Editor version range for each affected SDK before specifying its implementation.** Start with the checked-out repository README, then follow its linked platform/support docs and compare package metadata, dependency floors and release/CI configuration. Record the **oldest supported Editor version, each explicitly documented version family, and the newest explicitly supported family**; do not assume an unspecified future Unity release is supported. Chat, Video and the native fork must not inherit each other's limits by accident. Resolve or clearly flag contradictions between sources and identify the source/commit/date used. If you cannot access authoritative sources, mark the range **unverified** and add a prerequisite discovery task; do not invent a version range.

Source discipline:

- Use **conversation history** for intent, priorities, and decisions; use **source code/configuration** for verified implementation facts.
- Quote or paraphrase critical discoveries **inside the spec**, with a source path, version, and optionally a link. An external link is a pointer, not a replacement for essential context.
- Distinguish `Confirmed`, `Inferred`, `Assumed`, and `Unknown` where the difference matters.
- Do not hallucinate symbols, file paths, version numbers, tests, platforms, or the cause of a bug. If exact details are missing, write a discovery task with a concrete success condition.

### 2a. Unity version-range compatibility is a mandatory release constraint

Customers' Unity Editor versions are often frozen for years. Passing on the newest Editor never proves compatibility across the documented range.

The canonical baseline table, source-resolution rules, oldest-version API audit, cross-version verification approach, and release-gate requirements live in [`references/spec-template.md`](references/spec-template.md) (Section 7 & Section 9) and **must be verified and embedded in the generated spec**. In particular:

- **Oldest-first design & no silent floor increases:** Verify new Unity/C#/BCL APIs, UPM dependencies, `.asmdef` constraints, and native fork bindings/binaries against the oldest supported Editor. Any proposed support drop is a breaking change requiring explicit approval, never a quiet workaround.
- **Native fork parity:** Video's modified WebRTC fork must maintain the same Unity Editor and platform range as the Video SDK, verified via Video's shipped UPM package.
- **Risk-based, CI-first verification:** Prefer GitHub Actions CI for Editor/PlayMode matrix coverage and specify explicit Build Requests for local/device/clean-consumer checks that CI cannot run. Label every cell honestly (`Verified`, `Planned`, `Unavailable`, `Failed`, or `Excluded`).

### 3. Specify the solution and the work

Read `references/spec-template.md` and fill **all applicable sections**. Replace template text with actual facts; use `Not applicable — <reason>` for genuinely irrelevant sections. Describe:

- Architecture and intended behavior, including before/after data or control flow when relevant.
- What changes and what **must not** change; public APIs, serialization, files, assembly boundaries, package contents, and customer-facing behavior.
- Decision records (with rationale and rejected alternatives). For important tasks, also state **why this task exists**, not just what to edit.
- Concrete tasks ordered by dependency. Each task needs an ID, checkbox, objective, background/rationale, target components or paths (if known), implementation guidance, dependencies, edge cases, "done when", and verification.
- Separate implementation from validation, packaging/integration, and documentation where they are independently trackable deliverables. Include regression tests for changed behavior.
- An explicit definition of done and a **platform/consumer verification matrix** appropriate to this repo and change.

Do **not** overprescribe exact internals when multiple implementations would satisfy the agreed constraints. Conversely, if the discussion settled on a particular API, threading model, ownership rule, or approach, preserve it rather than leaving it as an open design choice.

### 4. Carry the Unity SDK consumer contract into every relevant spec

**Non-negotiable framing:** These repositories build Unity SDKs/plugins consumed inside **customers' existing Unity projects**, not standalone apps.

Section 7 of [`references/spec-template.md`](references/spec-template.md) holds the complete 10-point **SDK Consumer Compatibility Contract** (namespaces, `.asmdef` isolation, managed/native dependency coexistence including `Newtonsoft.Json` and official `com.unity.webrtc`, packaging/distribution, Unity version range, platform accuracy, lifecycle/performance, upgrade compatibility, and clean consumer-project smoke testing). Embed every relevant item in the generated spec, tie concrete checks to Section 8 task IDs, and mark genuinely inapplicable items with a reason rather than silently dropping them. Scope the verification matrix accurately to supported targets and CI/device realities.

### 5. Quality gate before writing the file

Evaluate the draft as if handing it to an agent with **only that Markdown file**:

- Can the agent explain *what failed / what is needed*, *why*, *what was decided*, and *why alternatives were rejected* without reading the old conversation?
- Does each task say **what to do, where, why, relevant caveats, dependencies, and how to prove it is done**?
- Are all important decisions, explicit constraints, examples, prior failed attempts, and platform/customer risks preserved? Are irrelevancies omitted?
- Are unverified assumptions and **blocking** questions explicit, rather than hidden guesses? Does the status correctly say `Ready`, `Ready with assumptions`, or `Blocked`?
- Does the spec **name and source the supported Unity version range**, protect the minimum Editor version, identify old-version API/dependency/native risks, and include oldest/newest/middle testing and the WebRTC-to-Video support-parity gate where relevant? Are unrun tests explicitly unverified?
- Is the final spec free of fake paths, invented results, private secrets, dangling placeholders, and references like "as discussed above"?
- Can progress be tracked by changing `- [ ]` to `- [x]` without renumbering tasks, and can a later agent resume from the remaining unchecked tasks?

If critical choices prevent safe implementation, do **not** fabricate them. Prefer producing the useful partial spec with clearly marked blocker(s) over refusing to write anything. Ask only questions that actually block an accurate handoff, and keep them in the file.

### 6. Deliver

Write the Markdown file; verify it exists, is valid UTF-8, uses Markdown checkboxes, and contains the SDK contract **and version-range compatibility matrix** where applicable. Reply with its path and a **brief** indication of any blocking decisions or unverified facts. Do not start implementation on behalf of the next agent.

## Template

**Required:** [`references/spec-template.md`](references/spec-template.md). Treat the template as a structure to fill, not boilerplate to copy unchanged. The generated spec must stand alone; it must not say "refer to the skill" for constraints or rationale.
