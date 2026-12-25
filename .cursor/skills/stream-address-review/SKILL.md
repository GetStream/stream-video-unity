---
name: stream-address-review
description: Evaluate PR review comments, address valid issues,
  verify the entire implementation, and push fixes.
disable-model-invocation: true
---

## Objective

Review feedback on the current pull request, independently
validate the reported issues, and address legitimate concerns
without introducing regressions or unnecessary changes.

## Workflow

### 1. Gather context

- Identify the PR associated with the current branch or session.
- Fetch only unresolved review threads and relevant PR review comments
  in compact form (avoid dumping resolved threads or raw multi-page API
  payloads into context).
- Understand the original task, requirements, and PR intent.
- Review the complete PR diff against its target branch.
- Inspect the surrounding code and relevant dependencies.

### 2. Evaluate review comments

For each comment:

- Understand the underlying concern, not just the suggested fix.
- Determine whether the reported issue is actually possible.
- Trace the relevant execution paths and data flow.
- Identify concrete scenarios in which the issue occurs.
- Consider existing safeguards, invariants, and constraints.
- Check whether the issue has already been addressed.

Classify each comment as:
- Valid
- Partially valid
- Invalid
- Already addressed

Do not blindly implement reviewer suggestions.
Do not dismiss feedback without investigating it.

### 3. Implement valid fixes

- Address the root cause rather than the symptom.
- Choose the most appropriate solution independently of the
  reviewer's proposed implementation.
- Consider how related review comments interact.
- Preserve existing behavior, architecture, and intended contracts.
- Add or update regression tests where appropriate.
- Avoid unrelated refactoring and speculative improvements.

### 4. Review the bigger picture

After implementing the fixes, perform a focused self-review of
the PR diff without re-reading unchanged files already inspected.

Verify:
- Original task requirements and acceptance criteria.
- Correctness across relevant execution paths.
- Edge cases and failure scenarios.
- Interactions between modified components.
- Backward compatibility.
- Security, performance, and data integrity where applicable.
- Whether any fix introduces a new issue elsewhere.

Investigate and fix any newly discovered regressions caused
by the implementation.

### 5. Validate and push

- Run cheap static checks (`.asmdef` boundaries, `#if` guards,
  oldest-supported Unity compatibility, `DocsCodeSamples/` impact, and
  any new `.meta` needs). Do not run local Unity builds or local tests
  unless explicitly requested; rely on GitHub Actions CI on the PR branch.
- Review the final diff.
- Ensure all valid review concerns have been addressed.
- Commit and push changes to the existing PR branch.
- Do not force-push or include unrelated local changes.
- Clearly report static checks performed, CI status, and a concise Build
  Request if local/device verification is needed.

### 6. Report

Provide a concise summary containing:
- Valid comments and how they were addressed.
- Rejected comments and the technical reasoning.
- Additional issues discovered during self-review.
- Validation results.
- Commit and PR links.

If no changes are necessary, do not create an empty commit.
