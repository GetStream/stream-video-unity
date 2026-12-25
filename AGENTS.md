# AGENTS.md

This repository is the official Stream Video SDK for Unity, for building video calls, audio rooms and live-streaming inside a Unity project.

- Communication is based on WebRTC and uses Stream's custom fork of Unity's `com.unity.webrtc` package.
- The distributable SDK is under `Packages/StreamVideo`.
- Customers integrate the plugin into established Unity projects and expect upgrades to preserve their code, assets, configuration, and existing behavior.

## Public repository

This repository is public. Every commit, and every pull request, even a closed one, can be read by anyone, and removing content once it was pushed needs GitHub Support. Never add details of Stream's private backend or internal tooling, in code, docs, scripts, agent instructions or skills:
- database names, schemas, tables and columns;
- service names, ports, topology and internal hostnames;
- names, paths and layout of private repositories, and their binaries and flags;
- internal environment variables, feature flags, test profiles and credentials;
- logs, configs or command output from those systems.

The public API, as the SDK uses it, is fine. Tooling and agent skills that need backend internals, such as running the backend locally, belong in a private repository. If a change needs such details, stop and ask instead of committing them.

## Vendored WebRTC package

`Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc` is a copy. It is not the source of truth.

- Do not change its C#, native binaries, or iOS framework in this repository first.
- Land the change in the WebRTC fork and merge it. Then copy that fork's `Runtime/` directory over `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/`.
- Do not replace this package's `package.json`, README, changelog, license, or third-party notices. They belong to the SDK.
- Do not copy `Editor` `.meta` files. Copy each changed `Editor` source file, including `Editor/BuildProcessor.cs` and the Editor asmdef.
- Tests that need a Stream call stay in `Packages/StreamVideo/Tests`.

A pull request that only edits the vendored package, with no matching fork change, is incomplete.

## Supported Environments

Consider Android, iOS, Windows, macOS, Linux, Unity Editor and player builds, Mono, and IL2CPP/AOT where supported.

Account for differences in:

- Unity versions, operating systems, hardware, devices, and network conditions.
- Main-thread and lifecycle requirements.
- Async operations, cancellation, synchronization, callbacks, events, and teardown.
- Native resources, memory, permissions, media capture, rendering, and audio routing.
- Conditional compilation, platform APIs, reflection, and managed-code stripping.
- Assembly definitions, Unity serialization, assets, prefabs, JSON models, and wire formats.
- Stream backend behavior and the custom WebRTC fork.

## Compatibility

Treat public and externally observable behavior as a customer contract, including:

- Public and protected APIs, interfaces, inheritance, overloads, defaults, and enum values.
- Namespaces, assembly names, package layout, serialized data, and configuration.
- Callback ordering and threads, exceptions, timing, lifecycle, and runtime behavior.

Avoid exposing underlying WebRTC implementation details through public APIs unless deliberately required.
Assume breaking changes are unacceptable unless explicitly planned for a major release with a migration strategy.

## Engineering Priorities

- Optimize for customer value, correctness, reliability, simplicity, maintainability, and backward compatibility.
- Prefer the smallest implementation that fully satisfies the requirement and fits existing architecture.
- Avoid speculative abstractions, unnecessary indirection, duplicate functionality, unrelated changes, and needless public API expansion.
- Base conclusions on evidence. Distinguish confirmed facts, inferred behavior, and unverified risks.
- Validate proportionately and state clearly what was not tested or could not be verified.
