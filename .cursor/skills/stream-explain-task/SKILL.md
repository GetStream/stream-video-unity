---
name: stream-explain-task
description: Investigate a task, explain the underlying problem
  with code examples, propose a solution, and implement it
  upon user approval.
disable-model-invocation: true
---

## Objective

Help me thoroughly understand a task before committing to
its implementation. Ground the explanation in the actual
codebase rather than assumptions or generic descriptions.

## Phase 1: Investigation

- Read the provided task, including its description,
  acceptance criteria, comments, and linked issues.
- Retrieve the Linear issue when an ID or URL is provided.
- Investigate the relevant codebase.
- Trace execution paths, dependencies, and data flow.
- Understand existing architectural decisions and constraints.
- Verify whether the described problem actually exists.
- Identify missing information or incorrect assumptions
  in the task description.

Do not modify code during this phase.

## Phase 2: Explanation

Structure the explanation as follows:

### What is the task?

Explain what needs to change in plain technical language.

### Why is it needed?

Explain the practical motivation and consequences of leaving
the current implementation unchanged.

### How does it currently work?

- Describe the relevant execution flow.
- Include actual code snippets from the codebase.
- Reference file paths and relevant line numbers.
- Focus on the code necessary to understand the problem.

### What exactly is wrong or missing?

- Identify the root cause.
- Provide concrete scenarios demonstrating the problem.
- Explain the expected versus actual behavior.
- For new features, explain the missing capability and why
  the existing implementation cannot accommodate it.

### Proposed solution

- Explain what should change and why.
- Show representative before-and-after code snippets.
- Identify affected files and components.
- Explain how the solution integrates with the existing
  architecture.
- Consider edge cases, compatibility, and side effects.
- Discuss alternative approaches when they offer meaningful
  trade-offs.
- Recommend the simplest solution that fully satisfies
  the requirements.

### Testing strategy

Explain which scenarios should be tested to demonstrate
correctness and prevent regressions.

## Phase 3: Approval

Stop after presenting the explanation and proposed solution.

Wait for my approval before making any changes.

Within this conversation, responses such as "ok", "approved",
"go ahead", or "implement" constitute explicit approval
to proceed with Phase 4.

If the investigation was long, recommend compacting context (`/compact`)
or executing Phase 4 in a fresh conversation once approved so
implementation does not carry full investigation history on every turn.

If I ask questions or request adjustments, continue the
discussion without implementing anything until approved.

## Phase 4: Implementation

After approval, proceed autonomously:

1. Fetch the latest changes from the remote repository.
2. Determine the appropriate base branch.
3. Create a dedicated Git worktree and feature branch,
   following repository naming conventions.
4. Perform all implementation work inside that worktree.
5. Preserve the original workspace and its local changes.
6. Implement the approved solution.
7. Follow existing project conventions and patterns.
8. Add or update appropriate tests.
9. Run cheap static checks (`.asmdef` boundaries, `#if` guards,
   oldest-supported Unity API/C# compatibility, `DocsCodeSamples/`
   references, `link.xml`, and new `.meta` file requirements). Do not run
   local Unity builds or local tests unless explicitly requested.
10. Perform a focused self-review of the complete diff.
11. Fix any discovered issues.
12. Commit and push the changes.
13. Create a pull request referencing the original task so GitHub Actions
    CI runs the test matrix.

Do not request additional confirmation for routine
implementation, commits, pushes, or PR creation.

If investigation during implementation reveals that the
approved approach is fundamentally flawed or requires a
material change in scope, explain the findings and obtain
approval for the revised approach.

## Phase 5: Delivery

Report:
- What was implemented.
- Any deviations from the approved solution.
- Static checks performed, CI status (or triggered PR checks), and a
  concise Build Request if local/device builds are required.
- Known limitations or unresolved concerns.
- Worktree path and branch name.
- Pull request URL.

Keep the worktree available for subsequent review and fixes.
Do not modify the Linear issue's status unless requested.
