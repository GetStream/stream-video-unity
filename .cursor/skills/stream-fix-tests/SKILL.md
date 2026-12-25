---
name: stream-fix-tests
description: Investigate failing PR tests and CI checks, fix their root causes, review the entire implementation, and push verified fixes.
disable-model-invocation: true
---

## Objective

Investigate failing tests and related CI checks on the current pull
request. Identify and fix the actual root cause without weakening tests,
changing intended behavior, or introducing regressions elsewhere.

## Workflow

### 1. Gather context

- Identify the PR associated with the current branch or session, its
  target branch, and the latest head commit. Use its existing worktree
  if one exists.
- Fetch a compact digest of the latest relevant CI results (failed jobs,
  failing NUnit test cases, and compiler/build errors) rather than dumping
  full raw CI logs into the main conversation. Deduplicate identical
  failures across matrix legs, distinguish current failures from
  superseded commits, and delegate raw log inspection to a lightweight
  subagent or deterministic filter script.
- Understand the original task, acceptance criteria, PR intent, and
  any relevant review feedback.
- Review the complete PR diff against its target branch and inspect
  the surrounding implementation, tests, and CI configuration.
- Identify shared root causes across failures rather than treating
  every failing assertion as a separate problem.

### 2. Investigate and establish the root cause

- Trace the failing execution paths, inputs, outputs, and assertions.
- Diagnose failures from the distilled CI test results, stack traces,
  and surrounding code first. Do not run local Unity builds or local test
  runs by default; rely on static verification and GitHub Actions CI, and
  run local Unity CLI commands only if the user explicitly asks.
- Establish the intended behavior using requirements, documented
  contracts, existing callers, and surrounding code. Do not assume
  either the implementation or the test is correct by default.
- When useful, compare the failure with the target branch under
  equivalent conditions to distinguish a PR regression from a
  pre-existing failure. Preserve the current workspace and local changes.
- Determine whether each failure is caused by:
  - Incorrect or incomplete implementation.
  - A legitimate intentional behavior change requiring test updates.
  - An incorrect test assumption, fixture, mock, or assertion.
  - A flaky or nondeterministic test.
  - A CI configuration, dependency, infrastructure, or environment issue.
  - A pre-existing unrelated failure.
- Base the diagnosis on evidence. Do not treat a successful rerun alone
  as proof that a failure was harmless or resolved.

### 3. Implement the appropriate fix

- Prefer fixing the implementation when it violates the intended
  behavior or an existing contract.
- Change a test only when there is concrete evidence that its expectation
  or setup is incorrect, obsolete, or incompatible with an explicitly
  required behavior change. Explain why the new expectation is correct.
- Preserve meaningful assertions and coverage. Do not skip tests,
  suppress failures, relax assertions, regenerate snapshots blindly,
  increase timeouts or add retries merely to make CI pass.
- Fix the root cause rather than masking symptoms or special-casing
  the failing test. Add or update regression tests where appropriate.
- For environment or infrastructure issues, make code or configuration
  changes only when justified. If appropriate, rerun the affected job
  and report any external blocker instead of inventing a code fix.
- Avoid unrelated refactoring and changes to pre-existing issues
  outside the PR scope. Report those separately.

### 4. Review the bigger picture

Perform a fresh self-review of the entire PR, not only the test fixes.

Verify:
- Original requirements and acceptance criteria remain satisfied.
- The fix preserves existing contracts and intended behavior.
- Related execution paths, callers, and components remain correct.
- Edge cases, failure scenarios, and interactions between fixes.
- Backward compatibility, security, performance, and data integrity
  where applicable.
- Tests still verify meaningful behavior and provide adequate coverage.
- No new regressions, workarounds, or unnecessary complexity have
  been introduced.

Fix newly discovered issues caused by the PR and repeat validation.

### 5. Validate and push

- Run cheap static verification before pushing (`.asmdef` boundaries,
  `#if STREAM_TESTS_ENABLED` and `#if UNITY_*` guards, oldest-supported
  Unity API/C# compatibility, `DocsCodeSamples/` references, `link.xml`,
  and note any new files needing Unity-generated `.meta` files).
- Do not run local Unity builds or local test runs unless explicitly
  requested. Rely on GitHub Actions CI on the PR branch to rerun the
  failing and affected test suites across the matrix.
- Review the final complete diff and ensure the changes address the
  root cause rather than merely turning checks green.
- Commit and push fixes to the existing PR branch. Do not force-push,
  merge the PR, or include unrelated local changes.
- Do not create an empty commit if no code changes are needed.
- Inspect the new CI results (via a compact digest) when available. If
  checks are pending, unavailable, or blocked, report their actual status.
  Do not claim CI is passing until the relevant checks have passed on the
  new commit.
- If a fix requires a local player build, iOS/desktop build, or device
  verification that CI does not cover, provide a concise Build Request
  (branch/commit, Unity version, target platform, scripting defines, and
  what to verify) instead of building locally.

### 6. Report

Provide a concise summary containing:
- Failed checks and their diagnosed root causes.
- Whether the implementation, tests, or environment were at fault,
  with evidence supporting that conclusion.
- Changes made and why they preserve intended behavior.
- Additional issues discovered during self-review.
- Static checks performed, latest known remote CI status, and any Build
  Request needed from the user.
- Remaining blockers or unrelated failures.
- Commit and PR links, when applicable.
