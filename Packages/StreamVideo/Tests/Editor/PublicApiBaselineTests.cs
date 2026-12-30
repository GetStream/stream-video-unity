#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Libs;
using UnityEngine;
using UnityPackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Verifies the committed 1.0 public API baseline for <see cref="IStreamVideoClient"/> (<c>StreamVideo.Core</c>)
    /// and <see cref="StreamDependenciesFactory"/> (<c>StreamVideo.Libs</c>).
    /// </summary>
    internal sealed class PublicApiBaselineTests
    {
        [Test]
        public void When_comparing_public_api_against_baseline_expect_exact_match()
        {
            var baselinePath = ResolveBaselineFilePath();
            Assert.That(File.Exists(baselinePath), Is.True,
                $"Public API baseline file not found at '{baselinePath}'.");

            var expected = NormalizeLineEndings(File.ReadAllText(baselinePath, Encoding.UTF8));
            var actual = GenerateBaselineSnapshot(TargetAssemblies);

            if (!string.Equals(expected, actual, StringComparison.Ordinal))
            {
                var diff = BuildUnifiedDiff(expected, actual);
                Assert.Fail(
                    "Public API surface does not match committed baseline " +
                    $"'Packages/StreamVideo/Tests/Editor/{BaselineFileName}'.\n" +
                    "If this public or protected API change is intentional, review the diff below and update the baseline file.\n\n" +
                    diff);
            }
        }

        [Test]
        public void When_public_api_changes_expect_baseline_diff_reports_added_and_removed_lines()
        {
            const string baseline =
                "public sealed class Sample.Widget\n" +
                "{\n" +
                "    public Widget();\n" +
                "    public string Name { get; }\n" +
                "    public void Run(int count = 1);\n" +
                "}\n";

            const string changed =
                "public sealed class Sample.Widget\n" +
                "{\n" +
                "    public Widget();\n" +
                "    public string Title { get; }\n" +
                "    public void Run(long count = 1L);\n" +
                "    public void Stop();\n" +
                "}\n";

            var diff = BuildUnifiedDiff(baseline, changed);

            Assert.That(diff, Does.Contain("-    public string Name { get; }"),
                "Diff must list removed public properties.");
            Assert.That(diff, Does.Contain("+    public string Title { get; }"),
                "Diff must list added public properties.");
            Assert.That(diff, Does.Contain("-    public void Run(int count = 1);"),
                "Diff must list the previous method signature.");
            Assert.That(diff, Does.Contain("+    public void Run(long count = 1L);"),
                "Diff must list the changed method signature.");
            Assert.That(diff, Does.Contain("+    public void Stop();"),
                "Diff must list newly added methods.");
        }

        [Test]
        public void When_generating_snapshot_for_fixture_type_expect_public_and_protected_surface_captured()
        {
            var snapshot = GenerateSnapshotForTypes(new[]
            {
                typeof(FixtureBase),
                typeof(FixtureDerived),
                typeof(FixtureEnum),
                typeof(FixtureStruct),
                typeof(FixtureDelegate<>),
                typeof(FixtureRefReadOnlyDelegate),
                typeof(FixtureInitAndRef),
                typeof(FixtureGenericOuter<>),
                typeof(FixtureGenericOuter<>.Inner),
                typeof(FixtureGenericOuter<>.GenericInner<>),
                typeof(FixtureGenericOuter<>.NestedDelegate<>),
            });

            Assert.That(snapshot, Does.Contain("protected FixtureBase();"),
                "Protected constructors on unsealed types must be captured.");
            Assert.That(snapshot, Does.Contain("public const int ConstantValue = 42;"),
                "Public constant fields with literal values must be captured.");
            Assert.That(snapshot, Does.Contain("protected readonly string ProtectedField;"),
                "Protected fields on unsealed types must be captured.");
            Assert.That(snapshot, Does.Contain("public event System.Action Changed;"),
                "Public events must be captured.");
            Assert.That(snapshot, Does.Contain("protected virtual int Score { get; set; }"),
                "Protected virtual properties must be captured.");
            Assert.That(snapshot, Does.Contain("public int PublicWithProtectedSetter { get; protected set; }"),
                "Public properties with protected setters must capture accessor visibility.");
            Assert.That(snapshot, Does.Contain("public string PublicWithProtectedInit { get; protected init; }"),
                "Public properties with protected init accessors must emit protected init.");
            Assert.That(snapshot, Does.Contain("public string InitOnlyName { get; init; }"),
                "Init-only setters must emit init instead of set.");
            Assert.That(snapshot, Does.Contain("public ref int RefValue { get; }"),
                "By-ref returning properties must preserve the ref modifier.");
            Assert.That(snapshot, Does.Contain("public ref readonly int RefReadOnlyValue { get; }"),
                "By-ref readonly returning properties must preserve the ref readonly modifier.");
            Assert.That(snapshot, Does.Contain("public ref int GetRefValue();"),
                "By-ref returning methods must preserve the ref modifier.");
            Assert.That(snapshot, Does.Contain("public ref readonly int GetRefReadOnlyValue();"),
                "By-ref readonly returning methods must preserve the ref readonly modifier.");
            Assert.That(snapshot, Does.Contain("public virtual string Format<T>(T value, out bool ok, params string[] tags) where T : struct;"),
                "Generic methods, constraints, out, and params modifiers must be captured.");
            Assert.That(snapshot, Does.Contain("public override string Format<T>(T value, out bool ok, params string[] tags) where T : struct;"),
                "Overrides on derived types must be captured.");
            Assert.That(snapshot, Does.Contain("First = 0,"),
                "Enum names and underlying numeric values must be captured.");
            Assert.That(snapshot, Does.Contain("Second = 5,"),
                "Non-contiguous enum values must be captured.");
            Assert.That(snapshot, Does.Contain("public readonly struct "),
                "Readonly struct modifier must be captured.");
            Assert.That(snapshot, Does.Contain("public static bool operator ==("),
                "Operator overloads must be captured.");
            Assert.That(snapshot, Does.Contain("public delegate void "),
                "Delegates must be captured in normalized single-line form.");
            Assert.That(snapshot, Does.Contain("public delegate ref readonly int StreamVideo.Tests.Editor.PublicApiBaselineTests.FixtureRefReadOnlyDelegate();"),
                "Delegates with ref readonly returns must preserve the ref readonly modifier.");
            Assert.That(snapshot, Does.Contain("<in TInput>(TInput input);"),
                "Delegate generic variance must be captured.");
            Assert.That(snapshot, Does.Contain("public sealed class StreamVideo.Tests.Editor.PublicApiBaselineTests.FixtureGenericOuter<T> where T : class\n{"),
                "Generic outer type header must include its type parameters and constraints.");
            Assert.That(snapshot, Does.Contain("public sealed class StreamVideo.Tests.Editor.PublicApiBaselineTests.FixtureGenericOuter<T>.Inner\n{"),
                "Nested type inside generic outer must include outer type parameters without copying outer constraints.");
            Assert.That(snapshot, Does.Contain("public sealed class StreamVideo.Tests.Editor.PublicApiBaselineTests.FixtureGenericOuter<T>.GenericInner<U> where U : struct\n{"),
                "Generic nested type inside generic outer must include both parameter lists and only its own constraints.");
            Assert.That(snapshot, Does.Contain("public delegate void StreamVideo.Tests.Editor.PublicApiBaselineTests.FixtureGenericOuter<T>.NestedDelegate<in U>(T outer, U inner) where U : System.IDisposable;\n"),
                "Nested delegate inside generic outer must include outer type parameters, own variance, and only its own constraints.");
            Assert.That(snapshot, Does.Not.Contain("InternalHelper"),
                "Internal members must be excluded from the public API snapshot.");
            Assert.That(snapshot, Does.Not.Contain("PrivateHelper"),
                "Private members must be excluded from the public API snapshot.");
            Assert.That(snapshot, Does.Not.Contain("PrivateProtectedHelper"),
                "Private protected members are not externally visible and must be excluded.");
            Assert.That(snapshot, Does.Not.Contain("BeginInvoke"),
                "Delegate runtime boilerplate methods must be normalized away.");
        }

        internal static string GenerateBaselineSnapshot(IEnumerable<Assembly> assemblies)
        {
            var orderedAssemblies = assemblies
                .Distinct()
                .OrderBy(a => a.GetName().Name, StringComparer.Ordinal)
                .ToList();

            var sb = new StringBuilder(65536);
            sb.Append("// StreamVideo 1.0 Public API Baseline\n");
            sb.Append("// Assemblies: ")
                .Append(string.Join(", ", orderedAssemblies.Select(a => a.GetName().Name)))
                .Append('\n');

            foreach (var assembly in orderedAssemblies)
            {
                var visibleTypes = assembly.GetTypes()
                    .Where(t => t.IsVisible && !IsCompilerGenerated(t))
                    .OrderBy(FormatTypeDefinitionName, StringComparer.Ordinal)
                    .ToList();

                sb.Append('\n');
                sb.Append("// Assembly: ").Append(assembly.GetName().Name).Append('\n');

                foreach (var type in visibleTypes)
                {
                    sb.Append('\n');
                    AppendTypeSnapshot(sb, type);
                }
            }

            return sb.ToString();
        }

        private static string GenerateSnapshotForTypes(IEnumerable<Type> types)
        {
            var sb = new StringBuilder();
            foreach (var type in types.OrderBy(FormatTypeDefinitionName, StringComparer.Ordinal))
            {
                AppendTypeSnapshot(sb, type);
                sb.Append('\n');
            }

            return sb.ToString();
        }

        private static void AppendTypeSnapshot(StringBuilder sb, Type type)
        {
            if (IsDelegate(type))
            {
                AppendDelegateSnapshot(sb, type);
                return;
            }

            if (type.IsEnum)
            {
                AppendEnumSnapshot(sb, type);
                return;
            }

            AppendTypeHeader(sb, type);
            sb.Append('\n');
            sb.Append("{\n");

            var members = CollectMemberLines(type);
            foreach (var line in members)
            {
                sb.Append("    ").Append(line).Append('\n');
            }

            sb.Append("}\n");
        }

        private static void AppendDelegateSnapshot(StringBuilder sb, Type type)
        {
            var invoke = type.GetMethod("Invoke", BindingFlags.Public | BindingFlags.Instance);
            var returnType = invoke != null
                ? FormatReturnType(invoke.ReturnParameter, invoke.ReturnType, invoke.ReturnTypeCustomAttributes)
                : "void";
            var parameters = invoke != null ? FormatParameters(invoke) : string.Empty;

            sb.Append("public delegate ")
                .Append(returnType)
                .Append(' ')
                .Append(FormatTypeDefinitionName(type))
                .Append('(')
                .Append(parameters)
                .Append(')')
                .Append(FormatGenericConstraints(type.IsGenericTypeDefinition ? GetOwnGenericArguments(type) : Array.Empty<Type>()))
                .Append(";\n");
        }

        private static void AppendEnumSnapshot(StringBuilder sb, Type type)
        {
            if (type.IsDefined(typeof(FlagsAttribute), false))
            {
                sb.Append("[System.Flags]\n");
            }

            var underlyingType = Enum.GetUnderlyingType(type);
            sb.Append("public enum ")
                .Append(FormatTypeDefinitionName(type))
                .Append(" : ")
                .Append(FormatTypeReference(underlyingType))
                .Append('\n');
            sb.Append("{\n");

            var isUnsigned = underlyingType == typeof(byte) ||
                             underlyingType == typeof(ushort) ||
                             underlyingType == typeof(uint) ||
                             underlyingType == typeof(ulong);

            var fields = type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(f => !f.IsSpecialName && !IsCompilerGenerated(f))
                .Select(f =>
                {
                    var raw = f.GetRawConstantValue();
                    var unsignedKey = isUnsigned ? Convert.ToUInt64(raw, CultureInfo.InvariantCulture) : 0UL;
                    var signedKey = isUnsigned ? 0L : Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                    var valueText = Convert.ToString(raw, CultureInfo.InvariantCulture);
                    return (f.Name, isUnsigned, unsignedKey, signedKey, valueText);
                })
                .OrderBy(x => x.isUnsigned ? x.unsignedKey : 0UL)
                .ThenBy(x => x.isUnsigned ? 0L : x.signedKey)
                .ThenBy(x => x.Name, StringComparer.Ordinal);

            foreach (var entry in fields)
            {
                sb.Append("    ")
                    .Append(entry.Name)
                    .Append(" = ")
                    .Append(entry.valueText)
                    .Append(",\n");
            }

            sb.Append("}\n");
        }

        private static void AppendTypeHeader(StringBuilder sb, Type type)
        {
            sb.Append("public ");
            if (type.IsInterface)
            {
                sb.Append("interface ");
            }
            else if (type.IsValueType)
            {
                if (HasReadOnlyAttribute(type))
                {
                    sb.Append("readonly ");
                }

                sb.Append("struct ");
            }
            else
            {
                if (type.IsAbstract && type.IsSealed)
                {
                    sb.Append("static ");
                }
                else if (type.IsAbstract)
                {
                    sb.Append("abstract ");
                }
                else if (type.IsSealed)
                {
                    sb.Append("sealed ");
                }

                sb.Append("class ");
            }

            sb.Append(FormatTypeDefinitionName(type));

            var baseEntries = new List<string>();
            if (!type.IsInterface && !type.IsValueType && type.BaseType != null && type.BaseType != typeof(object))
            {
                baseEntries.Add(FormatTypeReference(type.BaseType));
            }

            var directInterfaces = GetDirectVisibleInterfaces(type)
                .Select(FormatTypeReference)
                .OrderBy(n => n, StringComparer.Ordinal);
            baseEntries.AddRange(directInterfaces);

            if (baseEntries.Count > 0)
            {
                sb.Append(" : ").Append(string.Join(", ", baseEntries));
            }

            if (type.IsGenericTypeDefinition)
            {
                sb.Append(FormatGenericConstraints(GetOwnGenericArguments(type)));
            }
        }

        private static IEnumerable<Type> GetDirectVisibleInterfaces(Type type)
        {
            var visibleInterfaces = type.GetInterfaces()
                .Where(i => IsTypeVisible(i))
                .ToList();

            if (visibleInterfaces.Count == 0)
            {
                return Array.Empty<Type>();
            }

            // Exclude interfaces inherited from BaseType so runtime/Unity-version-specific BCL/Engine interfaces
            // (for example System.Runtime.InteropServices._Exception on NET_4_x vs STANDARD_2_x) never leak.
            var inherited = new HashSet<Type>();
            if (type.BaseType != null)
            {
                foreach (var baseIface in type.BaseType.GetInterfaces())
                {
                    inherited.Add(baseIface);
                }
            }

            // Also reduce transitively among visible interfaces (e.g. IOrderedCallback implied by IUnityLinkerProcessor).
            foreach (var iface in visibleInterfaces)
            {
                foreach (var parentIface in iface.GetInterfaces())
                {
                    inherited.Add(parentIface);
                }
            }

            return visibleInterfaces.Where(i => !inherited.Contains(i));
        }

        private static List<string> CollectMemberLines(Type type)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            var includeProtected = !type.IsSealed && !type.IsInterface && !type.IsValueType;
            var lines = new List<string>();

            // 1. Fields
            var fieldLines = new List<string>();
            foreach (var field in type.GetFields(flags))
            {
                if (field.IsSpecialName || IsCompilerGenerated(field))
                {
                    continue;
                }

                var accessibility = GetFieldAccessibility(field, includeProtected);
                if (accessibility == null)
                {
                    continue;
                }

                var sb = new StringBuilder();
                sb.Append(accessibility).Append(' ');
                if (field.IsLiteral && !field.IsInitOnly)
                {
                    sb.Append("const ");
                }
                else
                {
                    if (field.IsStatic)
                    {
                        sb.Append("static ");
                    }

                    if (field.IsInitOnly)
                    {
                        sb.Append("readonly ");
                    }
                }

                sb.Append(FormatTypeReference(field.FieldType))
                    .Append(' ')
                    .Append(field.Name);

                if (field.IsLiteral && !field.IsInitOnly)
                {
                    sb.Append(" = ").Append(FormatConstantValue(field.FieldType, field.GetRawConstantValue()));
                }

                sb.Append(';');
                fieldLines.Add(sb.ToString());
            }

            fieldLines.Sort(StringComparer.Ordinal);
            lines.AddRange(fieldLines);

            // 2. Constructors
            var ctorLines = new List<string>();
            var simpleTypeName = StripGenericArity(type.Name);
            foreach (var ctor in type.GetConstructors(flags))
            {
                if (ctor.IsStatic || IsCompilerGenerated(ctor))
                {
                    continue;
                }

                var accessibility = GetMethodAccessibility(ctor, includeProtected);
                if (accessibility == null)
                {
                    continue;
                }

                ctorLines.Add($"{accessibility} {simpleTypeName}({FormatParameters(ctor)});");
            }

            ctorLines.Sort(StringComparer.Ordinal);
            lines.AddRange(ctorLines);

            // Track property and event accessor methods so they are not duplicated in the Methods section.
            var accessorMethods = new HashSet<MethodInfo>();

            // 3. Properties
            var propLines = new List<string>();
            foreach (var prop in type.GetProperties(flags))
            {
                var getter = prop.GetGetMethod(true);
                var setter = prop.GetSetMethod(true);
                if (getter != null)
                {
                    accessorMethods.Add(getter);
                }

                if (setter != null)
                {
                    accessorMethods.Add(setter);
                }

                if (IsCompilerGenerated(prop))
                {
                    continue;
                }

                var getAccess = GetMethodAccessibility(getter, includeProtected);
                var setAccess = GetMethodAccessibility(setter, includeProtected);
                if (getAccess == null && setAccess == null)
                {
                    continue;
                }

                var primaryAccessor = getAccess == "public" ? getter
                    : setAccess == "public" ? setter
                    : getter ?? setter;

                var propAccess = (getAccess == "public" || setAccess == "public") ? "public" : "protected";
                var modifiers = type.IsInterface ? string.Empty : FormatMethodModifiers(type, primaryAccessor);

                var sb = new StringBuilder();
                if (!type.IsInterface)
                {
                    sb.Append(propAccess).Append(' ');
                    if (!string.IsNullOrEmpty(modifiers))
                    {
                        sb.Append(modifiers).Append(' ');
                    }
                }

                sb.Append(FormatReturnType(getter?.ReturnParameter, prop.PropertyType, prop)).Append(' ');

                var indexParams = prop.GetIndexParameters();
                if (indexParams.Length > 0)
                {
                    sb.Append("this[")
                        .Append(string.Join(", ", indexParams.Select(p => FormatParameter(p, isExtensionThis: false))))
                        .Append(']');
                }
                else
                {
                    sb.Append(prop.Name);
                }

                sb.Append(" { ");
                if (getAccess != null)
                {
                    if (!type.IsInterface && propAccess == "public" && getAccess == "protected")
                    {
                        sb.Append("protected ");
                    }

                    sb.Append("get; ");
                }

                if (setAccess != null)
                {
                    if (!type.IsInterface && propAccess == "public" && setAccess == "protected")
                    {
                        sb.Append("protected ");
                    }

                    sb.Append(IsInitOnlySetter(setter) ? "init; " : "set; ");
                }

                sb.Append('}');
                propLines.Add(sb.ToString());
            }

            propLines.Sort(StringComparer.Ordinal);
            lines.AddRange(propLines);

            // 4. Events
            var eventLines = new List<string>();
            foreach (var evt in type.GetEvents(flags))
            {
                var adder = evt.GetAddMethod(true);
                var remover = evt.GetRemoveMethod(true);
                var raiser = evt.GetRaiseMethod(true);
                if (adder != null)
                {
                    accessorMethods.Add(adder);
                }

                if (remover != null)
                {
                    accessorMethods.Add(remover);
                }

                if (raiser != null)
                {
                    accessorMethods.Add(raiser);
                }

                if (IsCompilerGenerated(evt))
                {
                    continue;
                }

                var primary = adder ?? remover;
                var accessibility = GetMethodAccessibility(primary, includeProtected);
                if (accessibility == null)
                {
                    continue;
                }

                var sb = new StringBuilder();
                if (!type.IsInterface)
                {
                    sb.Append(accessibility).Append(' ');
                    var modifiers = FormatMethodModifiers(type, primary);
                    if (!string.IsNullOrEmpty(modifiers))
                    {
                        sb.Append(modifiers).Append(' ');
                    }
                }

                sb.Append("event ")
                    .Append(FormatTypeReference(evt.EventHandlerType))
                    .Append(' ')
                    .Append(evt.Name)
                    .Append(';');
                eventLines.Add(sb.ToString());
            }

            eventLines.Sort(StringComparer.Ordinal);
            lines.AddRange(eventLines);

            // 5. Methods & Operators
            var methodLines = new List<string>();
            foreach (var method in type.GetMethods(flags))
            {
                if (accessorMethods.Contains(method) || IsCompilerGenerated(method))
                {
                    continue;
                }

                if (method.IsSpecialName && !method.Name.StartsWith("op_", StringComparison.Ordinal))
                {
                    continue;
                }

                if (IsExcludedDebugOnlyMember(type, method))
                {
                    continue;
                }

                var accessibility = GetMethodAccessibility(method, includeProtected);
                if (accessibility == null)
                {
                    continue;
                }

                methodLines.Add(FormatMethod(type, method, accessibility));
            }

            methodLines.Sort(StringComparer.Ordinal);
            lines.AddRange(methodLines);

            return lines;
        }

        private static bool IsExcludedDebugOnlyMember(Type type, MethodInfo method)
        {
#if STREAM_DEBUG_ENABLED
            // SendDebugLogs is intentionally compiled only under #if STREAM_DEBUG_ENABLED (not defined in CI or
            // release builds). Exclude it only when STREAM_DEBUG_ENABLED is active locally so CI still catches any
            // accidental removal of the #if STREAM_DEBUG_ENABLED guard.
            if (method.Name == "SendDebugLogs" &&
                (type == typeof(IStreamVideoClient) || type == typeof(StreamVideoClient)))
            {
                return true;
            }
#endif
            return false;
        }

        private static string FormatMethod(Type declaringType, MethodInfo method, string accessibility)
        {
            var sb = new StringBuilder();
            if (!declaringType.IsInterface)
            {
                sb.Append(accessibility).Append(' ');
                var modifiers = FormatMethodModifiers(declaringType, method);
                if (!string.IsNullOrEmpty(modifiers))
                {
                    sb.Append(modifiers).Append(' ');
                }
            }

            if (method.IsSpecialName && method.Name == "op_Implicit")
            {
                sb.Append("implicit operator ")
                    .Append(FormatTypeReference(method.ReturnType))
                    .Append('(')
                    .Append(FormatParameters(method))
                    .Append(");");
                return sb.ToString();
            }

            if (method.IsSpecialName && method.Name == "op_Explicit")
            {
                sb.Append("explicit operator ")
                    .Append(FormatTypeReference(method.ReturnType))
                    .Append('(')
                    .Append(FormatParameters(method))
                    .Append(");");
                return sb.ToString();
            }

            sb.Append(FormatReturnType(method.ReturnParameter, method.ReturnType, method.ReturnTypeCustomAttributes))
                .Append(' ');

            if (method.IsSpecialName && OperatorSymbols.TryGetValue(method.Name, out var opSymbol))
            {
                sb.Append("operator ").Append(opSymbol);
            }
            else
            {
                sb.Append(method.Name);
            }

            if (method.IsGenericMethodDefinition)
            {
                var genericArgs = method.GetGenericArguments();
                sb.Append('<')
                    .Append(string.Join(", ", genericArgs.Select(a => a.Name)))
                    .Append('>');
            }

            sb.Append('(').Append(FormatParameters(method)).Append(')');

            if (method.IsGenericMethodDefinition)
            {
                sb.Append(FormatGenericConstraints(method.GetGenericArguments()));
            }

            sb.Append(';');
            return sb.ToString();
        }

        private static string FormatMethodModifiers(Type declaringType, MethodInfo method)
        {
            if (method == null)
            {
                return string.Empty;
            }

            if (method.IsStatic)
            {
                return "static";
            }

            if (method.IsAbstract)
            {
                return "abstract";
            }

            var baseDefinition = method.GetBaseDefinition();
            var isOverride = baseDefinition != null && baseDefinition.DeclaringType != method.DeclaringType;
            if (isOverride)
            {
                // Omit redundant "sealed" on sealed classes/structs to avoid Mono vs .NET IsFinal metadata differences.
                return !declaringType.IsSealed && method.IsFinal ? "sealed override" : "override";
            }

            if (method.IsVirtual && !method.IsFinal)
            {
                return "virtual";
            }

            return string.Empty;
        }

        private static string FormatParameters(MethodBase method)
        {
            var parameters = method.GetParameters();
            if (parameters.Length == 0)
            {
                return string.Empty;
            }

            var isExtension = method.IsStatic && method.IsDefined(typeof(ExtensionAttribute), false);
            var parts = new string[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                parts[i] = FormatParameter(parameters[i], isExtensionThis: isExtension && i == 0);
            }

            return string.Join(", ", parts);
        }

        private static string FormatParameter(ParameterInfo parameter, bool isExtensionThis)
        {
            var sb = new StringBuilder();
            if (isExtensionThis)
            {
                sb.Append("this ");
            }

            var paramType = parameter.ParameterType;
            if (paramType.IsByRef)
            {
                var elementType = paramType.GetElementType();
                if (parameter.IsOut && !parameter.IsIn)
                {
                    sb.Append("out ");
                }
                else if (parameter.IsIn || HasReadOnlyAttribute(parameter))
                {
                    sb.Append("in ");
                }
                else
                {
                    sb.Append("ref ");
                }

                paramType = elementType;
            }
            else if (parameter.IsDefined(typeof(ParamArrayAttribute), false))
            {
                sb.Append("params ");
            }

            sb.Append(FormatTypeReference(paramType));
            if (!string.IsNullOrEmpty(parameter.Name))
            {
                sb.Append(' ').Append(parameter.Name);
            }

            if (parameter.HasDefaultValue)
            {
                sb.Append(" = ").Append(FormatConstantValue(paramType, parameter.RawDefaultValue));
            }

            return sb.ToString();
        }

        private static string FormatConstantValue(Type targetType, object value)
        {
            if (value == null || value == DBNull.Value || value == Missing.Value)
            {
                if (targetType.IsValueType && Nullable.GetUnderlyingType(targetType) == null)
                {
                    return "default";
                }

                return "null";
            }

            var enumType = targetType.IsEnum ? targetType : Nullable.GetUnderlyingType(targetType);
            if (enumType != null && enumType.IsEnum)
            {
                var enumValue = value.GetType() == enumType ? value : Enum.ToObject(enumType, value);
                var name = Enum.GetName(enumType, enumValue);
                var enumTypeName = FormatTypeReference(enumType);
                if (!string.IsNullOrEmpty(name))
                {
                    return $"{enumTypeName}.{name}";
                }

                return $"({enumTypeName}){Convert.ToString(value, CultureInfo.InvariantCulture)}";
            }

            if (targetType.IsValueType &&
                !targetType.IsPrimitive &&
                targetType != typeof(decimal) &&
                Nullable.GetUnderlyingType(targetType) == null)
            {
                return "default";
            }

            switch (value)
            {
                case bool b:
                    return b ? "true" : "false";
                case string s:
                    return "\"" + EscapeString(s) + "\"";
                case char c:
                    return "'" + EscapeChar(c) + "'";
                case float f:
                    if (float.IsNaN(f)) return "float.NaN";
                    if (float.IsPositiveInfinity(f)) return "float.PositiveInfinity";
                    if (float.IsNegativeInfinity(f)) return "float.NegativeInfinity";
                    return f.ToString("G", CultureInfo.InvariantCulture) + "f";
                case double d:
                    if (double.IsNaN(d)) return "double.NaN";
                    if (double.IsPositiveInfinity(d)) return "double.PositiveInfinity";
                    if (double.IsNegativeInfinity(d)) return "double.NegativeInfinity";
                    return d.ToString("G", CultureInfo.InvariantCulture) + "d";
                case decimal m:
                    return m.ToString(CultureInfo.InvariantCulture) + "m";
                case long l:
                    return l.ToString(CultureInfo.InvariantCulture) + "L";
                case uint u:
                    return u.ToString(CultureInfo.InvariantCulture) + "u";
                case ulong ul:
                    return ul.ToString(CultureInfo.InvariantCulture) + "UL";
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        private static string EscapeString(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\0': sb.Append("\\0"); break;
                    default: sb.Append(c); break;
                }
            }

            return sb.ToString();
        }

        private static string EscapeChar(char c)
        {
            switch (c)
            {
                case '\\': return "\\\\";
                case '\'': return "\\'";
                case '\r': return "\\r";
                case '\n': return "\\n";
                case '\t': return "\\t";
                case '\0': return "\\0";
                default: return c.ToString();
            }
        }

        private static string FormatTypeDefinitionName(Type type)
        {
            if (!type.IsGenericTypeDefinition)
            {
                return BuildQualifiedNameWithoutGenerics(type);
            }

            var allArgs = type.GetGenericArguments();
            var chain = new List<Type>();
            for (var current = type; current != null; current = current.DeclaringType)
            {
                chain.Add(current);
            }

            chain.Reverse();

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(chain[0].Namespace))
            {
                sb.Append(chain[0].Namespace).Append('.');
            }

            var argOffset = 0;
            for (var i = 0; i < chain.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append('.');
                }

                var part = chain[i];
                var arity = GetGenericArity(part.Name);
                sb.Append(StripGenericArity(part.Name));

                if (arity > 0 && argOffset + arity <= allArgs.Length)
                {
                    var includeVariance = i == chain.Count - 1 && (type.IsInterface || IsDelegate(type));
                    sb.Append('<');
                    for (var j = 0; j < arity; j++)
                    {
                        if (j > 0)
                        {
                            sb.Append(", ");
                        }

                        sb.Append(FormatGenericParameterDeclaration(allArgs[argOffset + j], includeVariance));
                    }

                    sb.Append('>');
                    argOffset += arity;
                }
            }

            return sb.ToString();
        }

        private static string FormatGenericParameterDeclaration(Type genericParam, bool includeVariance)
        {
            if (includeVariance)
            {
                var variance = genericParam.GenericParameterAttributes & GenericParameterAttributes.VarianceMask;
                if (variance == GenericParameterAttributes.Covariant)
                {
                    return "out " + genericParam.Name;
                }

                if (variance == GenericParameterAttributes.Contravariant)
                {
                    return "in " + genericParam.Name;
                }
            }

            return genericParam.Name;
        }

        private static string FormatGenericConstraints(Type[] genericParameters)
        {
            if (genericParameters == null || genericParameters.Length == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            foreach (var gp in genericParameters)
            {
                if (!gp.IsGenericParameter)
                {
                    continue;
                }

                var clauses = new List<string>();
                var special = gp.GenericParameterAttributes & GenericParameterAttributes.SpecialConstraintMask;
                var isStruct = (special & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
                var isClass = (special & GenericParameterAttributes.ReferenceTypeConstraint) != 0;
                var hasNew = (special & GenericParameterAttributes.DefaultConstructorConstraint) != 0 && !isStruct;

                if (isStruct)
                {
                    clauses.Add("struct");
                }
                else if (isClass)
                {
                    clauses.Add("class");
                }

                var typeConstraints = gp.GetGenericParameterConstraints()
                    .Where(c => !(isStruct && c == typeof(ValueType)))
                    .ToList();

                var baseClassConstraint = typeConstraints.FirstOrDefault(c => !c.IsInterface);
                if (baseClassConstraint != null)
                {
                    clauses.Add(FormatTypeReference(baseClassConstraint));
                }

                var interfaceConstraints = typeConstraints
                    .Where(c => c.IsInterface)
                    .Select(FormatTypeReference)
                    .OrderBy(n => n, StringComparer.Ordinal);
                clauses.AddRange(interfaceConstraints);

                if (hasNew)
                {
                    clauses.Add("new()");
                }

                if (clauses.Count > 0)
                {
                    sb.Append(" where ").Append(gp.Name).Append(" : ").Append(string.Join(", ", clauses));
                }
            }

            return sb.ToString();
        }

        private static string FormatTypeReference(Type type)
        {
            if (type == null)
            {
                return "void";
            }

            if (type.IsGenericParameter)
            {
                return type.Name;
            }

            if (type.IsByRef)
            {
                return FormatTypeReference(type.GetElementType());
            }

            if (type.IsPointer)
            {
                return FormatTypeReference(type.GetElementType()) + "*";
            }

            if (type.IsArray)
            {
                var ranks = new List<int>();
                var current = type;
                while (current.IsArray)
                {
                    ranks.Add(current.GetArrayRank());
                    current = current.GetElementType();
                }

                var sb = new StringBuilder(FormatTypeReference(current));
                foreach (var rank in ranks)
                {
                    sb.Append('[');
                    if (rank > 1)
                    {
                        sb.Append(new string(',', rank - 1));
                    }

                    sb.Append(']');
                }

                return sb.ToString();
            }

            if (PrimitiveAliases.TryGetValue(type, out var alias))
            {
                return alias;
            }

            var nullableUnderlying = Nullable.GetUnderlyingType(type);
            if (nullableUnderlying != null)
            {
                return FormatTypeReference(nullableUnderlying) + "?";
            }

            if (!type.IsGenericType)
            {
                return BuildQualifiedNameWithoutGenerics(type);
            }

            var definition = type.GetGenericTypeDefinition();
            var allArgs = type.GetGenericArguments();
            return FormatGenericChain(definition, allArgs);
        }

        private static string FormatGenericChain(Type definition, Type[] allArgs)
        {
            var chain = new List<Type>();
            for (var current = definition; current != null; current = current.DeclaringType)
            {
                chain.Add(current);
            }

            chain.Reverse();

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(chain[0].Namespace))
            {
                sb.Append(chain[0].Namespace).Append('.');
            }

            var argOffset = 0;
            for (var i = 0; i < chain.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append('.');
                }

                var part = chain[i];
                var arity = GetGenericArity(part.Name);
                sb.Append(StripGenericArity(part.Name));

                if (arity > 0)
                {
                    sb.Append('<');
                    for (var j = 0; j < arity; j++)
                    {
                        if (j > 0)
                        {
                            sb.Append(", ");
                        }

                        sb.Append(FormatTypeReference(allArgs[argOffset + j]));
                    }

                    sb.Append('>');
                    argOffset += arity;
                }
            }

            return sb.ToString();
        }

        private static string BuildQualifiedNameWithoutGenerics(Type type)
        {
            var chain = new List<Type>();
            for (var current = type; current != null; current = current.DeclaringType)
            {
                chain.Add(current);
            }

            chain.Reverse();

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(chain[0].Namespace))
            {
                sb.Append(chain[0].Namespace).Append('.');
            }

            for (var i = 0; i < chain.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append('.');
                }

                sb.Append(StripGenericArity(chain[i].Name));
            }

            return sb.ToString();
        }

        private static Type[] GetOwnGenericArguments(Type type)
        {
            var all = type.GetGenericArguments();
            var arity = GetGenericArity(type.Name);
            if (arity <= 0 || arity > all.Length)
            {
                return Array.Empty<Type>();
            }

            return all.Skip(all.Length - arity).ToArray();
        }

        private static int GetGenericArity(string name)
        {
            var tickIndex = name.IndexOf('`');
            if (tickIndex < 0)
            {
                return 0;
            }

            return int.TryParse(name.Substring(tickIndex + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var arity)
                ? arity
                : 0;
        }

        private static string StripGenericArity(string name)
        {
            var tickIndex = name.IndexOf('`');
            return tickIndex >= 0 ? name.Substring(0, tickIndex) : name;
        }

        private static string GetMethodAccessibility(MethodBase method, bool includeProtected)
        {
            if (method == null)
            {
                return null;
            }

            if (method.IsPublic)
            {
                return "public";
            }

            if (includeProtected && (method.IsFamily || method.IsFamilyOrAssembly))
            {
                return "protected";
            }

            return null;
        }

        private static string GetFieldAccessibility(FieldInfo field, bool includeProtected)
        {
            if (field == null)
            {
                return null;
            }

            if (field.IsPublic)
            {
                return "public";
            }

            if (includeProtected && (field.IsFamily || field.IsFamilyOrAssembly))
            {
                return "protected";
            }

            return null;
        }

        private static bool IsDelegate(Type type)
            => typeof(MulticastDelegate).IsAssignableFrom(type) && type != typeof(MulticastDelegate);

        private static bool IsTypeVisible(Type type)
        {
            if (!type.IsVisible)
            {
                return false;
            }

            if (type.IsGenericType)
            {
                foreach (var arg in type.GetGenericArguments())
                {
                    if (!arg.IsGenericParameter && !IsTypeVisible(arg))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool IsCompilerGenerated(MemberInfo member)
            => member.IsDefined(typeof(CompilerGeneratedAttribute), false) ||
               member.Name.StartsWith("<", StringComparison.Ordinal);

        private static string FormatReturnType(
            ParameterInfo returnParameter,
            Type returnType,
            ICustomAttributeProvider fallbackReadOnlyProvider = null)
        {
            var effectiveType = returnParameter?.ParameterType ?? returnType;
            if (effectiveType != null && effectiveType.IsByRef)
            {
                var isReadOnly = HasReadOnlyAttribute(returnParameter) || HasReadOnlyAttribute(fallbackReadOnlyProvider);
                return (isReadOnly ? "ref readonly " : "ref ") + FormatTypeReference(effectiveType.GetElementType());
            }

            return FormatTypeReference(effectiveType);
        }

        private static bool IsInitOnlySetter(MethodInfo setter)
        {
            var returnParam = setter?.ReturnParameter;
            if (returnParam == null)
            {
                return false;
            }

            var requiredModifiers = returnParam.GetRequiredCustomModifiers();
            if (requiredModifiers == null)
            {
                return false;
            }

            foreach (var modifier in requiredModifiers)
            {
                if (modifier.FullName == "System.Runtime.CompilerServices.IsExternalInit")
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasReadOnlyAttribute(ICustomAttributeProvider provider)
        {
            if (provider == null)
            {
                return false;
            }

            // Match by FullName because NET_4_x embeds an internal compiler-synthesized IsReadOnlyAttribute
            // while STANDARD_2_x references the one from netstandard.
            foreach (var attr in provider.GetCustomAttributes(false))
            {
                if (attr.GetType().FullName == "System.Runtime.CompilerServices.IsReadOnlyAttribute")
                {
                    return true;
                }
            }

            return false;
        }

        private static string NormalizeLineEndings(string text)
            => text.Replace("\r\n", "\n").Replace("\r", "\n");

        private static string ResolveBaselineFilePath([CallerFilePath] string callerFilePath = "")
        {
            var packageInfo = UnityPackageInfo.FindForAssembly(typeof(PublicApiBaselineTests).Assembly);
            if (packageInfo != null && !string.IsNullOrEmpty(packageInfo.resolvedPath))
            {
                var packageCandidate = Path.Combine(packageInfo.resolvedPath, "Tests", "Editor", BaselineFileName);
                if (File.Exists(packageCandidate))
                {
                    return packageCandidate;
                }
            }

            if (!string.IsNullOrEmpty(Application.dataPath))
            {
                var projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
                if (!string.IsNullOrEmpty(projectRoot))
                {
                    var repoCandidate = Path.Combine(projectRoot, "Packages", "StreamVideo", "Tests", "Editor", BaselineFileName);
                    if (File.Exists(repoCandidate))
                    {
                        return repoCandidate;
                    }
                }
            }

            if (!string.IsNullOrEmpty(callerFilePath))
            {
                var callerDir = Path.GetDirectoryName(callerFilePath);
                if (!string.IsNullOrEmpty(callerDir))
                {
                    return Path.Combine(callerDir, BaselineFileName);
                }
            }

            return BaselineFileName;
        }

        internal static string BuildUnifiedDiff(string expectedText, string actualText)
        {
            var expectedLines = SplitLines(expectedText);
            var actualLines = SplitLines(actualText);

            var ops = ComputeLineDiff(expectedLines, actualLines);
            var removedCount = ops.Count(o => o.Kind == DiffKind.Remove);
            var addedCount = ops.Count(o => o.Kind == DiffKind.Add);

            var sb = new StringBuilder();
            sb.Append($"--- {BaselineFileName} (committed baseline)\n");
            sb.Append($"+++ {BaselineFileName} (current assemblies)\n");
            sb.Append($"Summary: -{removedCount} removed, +{addedCount} added\n");

            const int contextLines = 3;
            const int maxOutputLines = 200;
            var emittedLines = 0;

            var changedIndices = new List<int>();
            for (var i = 0; i < ops.Count; i++)
            {
                if (ops[i].Kind != DiffKind.Equal)
                {
                    changedIndices.Add(i);
                }
            }

            var hunkIndex = 0;
            while (hunkIndex < changedIndices.Count)
            {
                var start = Math.Max(0, changedIndices[hunkIndex] - contextLines);
                var end = Math.Min(ops.Count - 1, changedIndices[hunkIndex] + contextLines);

                while (hunkIndex + 1 < changedIndices.Count &&
                       changedIndices[hunkIndex + 1] - contextLines <= end + 1)
                {
                    hunkIndex++;
                    end = Math.Min(ops.Count - 1, changedIndices[hunkIndex] + contextLines);
                }

                var oldStart = ops[start].OldLine;
                var newStart = ops[start].NewLine;
                var oldLen = 0;
                var newLen = 0;
                for (var k = start; k <= end; k++)
                {
                    if (ops[k].Kind != DiffKind.Add) oldLen++;
                    if (ops[k].Kind != DiffKind.Remove) newLen++;
                }

                sb.Append($"@@ -{oldStart},{oldLen} +{newStart},{newLen} @@\n");
                emittedLines++;

                for (var k = start; k <= end; k++)
                {
                    if (emittedLines >= maxOutputLines)
                    {
                        sb.Append("... diff truncated (more than 200 lines). ...\n");
                        return sb.ToString();
                    }

                    var prefix = ops[k].Kind == DiffKind.Remove ? '-'
                        : ops[k].Kind == DiffKind.Add ? '+'
                        : ' ';
                    sb.Append(prefix).Append(ops[k].Text).Append('\n');
                    emittedLines++;
                }

                hunkIndex++;
            }

            return sb.ToString();
        }

        private static string[] SplitLines(string text)
        {
            var normalized = NormalizeLineEndings(text);
            if (normalized.EndsWith("\n", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(0, normalized.Length - 1);
            }

            return normalized.Length == 0 ? Array.Empty<string>() : normalized.Split('\n');
        }

        private static List<DiffOp> ComputeLineDiff(string[] a, string[] b)
        {
            // Trim common prefix and suffix to keep the LCS table small and fast even for large snapshots.
            var prefix = 0;
            var minLen = Math.Min(a.Length, b.Length);
            while (prefix < minLen && string.Equals(a[prefix], b[prefix], StringComparison.Ordinal))
            {
                prefix++;
            }

            var suffix = 0;
            while (suffix < minLen - prefix &&
                   string.Equals(a[a.Length - 1 - suffix], b[b.Length - 1 - suffix], StringComparison.Ordinal))
            {
                suffix++;
            }

            var aMidLen = a.Length - prefix - suffix;
            var bMidLen = b.Length - prefix - suffix;

            var ops = new List<DiffOp>(Math.Max(a.Length, b.Length));
            for (var i = 0; i < prefix; i++)
            {
                ops.Add(new DiffOp(DiffKind.Equal, a[i], i + 1, i + 1));
            }

            // Guard memory if both trimmed middles are huge (fallback to simple line-by-line diff).
            if ((long)aMidLen * bMidLen <= 4_000_000L)
            {
                var lcs = new int[aMidLen + 1, bMidLen + 1];
                for (var i = aMidLen - 1; i >= 0; i--)
                {
                    for (var j = bMidLen - 1; j >= 0; j--)
                    {
                        if (string.Equals(a[prefix + i], b[prefix + j], StringComparison.Ordinal))
                        {
                            lcs[i, j] = lcs[i + 1, j + 1] + 1;
                        }
                        else
                        {
                            lcs[i, j] = Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
                        }
                    }
                }

                var ai = 0;
                var bi = 0;
                while (ai < aMidLen && bi < bMidLen)
                {
                    if (string.Equals(a[prefix + ai], b[prefix + bi], StringComparison.Ordinal))
                    {
                        ops.Add(new DiffOp(DiffKind.Equal, a[prefix + ai], prefix + ai + 1, prefix + bi + 1));
                        ai++;
                        bi++;
                    }
                    else if (lcs[ai + 1, bi] >= lcs[ai, bi + 1])
                    {
                        ops.Add(new DiffOp(DiffKind.Remove, a[prefix + ai], prefix + ai + 1, prefix + bi + 1));
                        ai++;
                    }
                    else
                    {
                        ops.Add(new DiffOp(DiffKind.Add, b[prefix + bi], prefix + ai + 1, prefix + bi + 1));
                        bi++;
                    }
                }

                while (ai < aMidLen)
                {
                    ops.Add(new DiffOp(DiffKind.Remove, a[prefix + ai], prefix + ai + 1, prefix + bi + 1));
                    ai++;
                }

                while (bi < bMidLen)
                {
                    ops.Add(new DiffOp(DiffKind.Add, b[prefix + bi], prefix + ai + 1, prefix + bi + 1));
                    bi++;
                }
            }
            else
            {
                for (var i = 0; i < aMidLen; i++)
                {
                    ops.Add(new DiffOp(DiffKind.Remove, a[prefix + i], prefix + i + 1, prefix + 1));
                }

                for (var j = 0; j < bMidLen; j++)
                {
                    ops.Add(new DiffOp(DiffKind.Add, b[prefix + j], prefix + aMidLen + 1, prefix + j + 1));
                }
            }

            for (var i = 0; i < suffix; i++)
            {
                var oldIdx = a.Length - suffix + i;
                var newIdx = b.Length - suffix + i;
                ops.Add(new DiffOp(DiffKind.Equal, a[oldIdx], oldIdx + 1, newIdx + 1));
            }

            return ops;
        }

        private enum DiffKind
        {
            Equal,
            Remove,
            Add,
        }

        private readonly struct DiffOp
        {
            public DiffKind Kind { get; }
            public string Text { get; }
            public int OldLine { get; }
            public int NewLine { get; }

            public DiffOp(DiffKind kind, string text, int oldLine, int newLine)
            {
                Kind = kind;
                Text = text;
                OldLine = oldLine;
                NewLine = newLine;
            }
        }

        private abstract class FixtureBase
        {
            public const int ConstantValue = 42;
            protected readonly string ProtectedField;

            protected FixtureBase()
            {
                ProtectedField = string.Empty;
            }

            protected virtual int Score { get; set; }

            public int PublicWithProtectedSetter { get; protected set; }

            public string PublicWithProtectedInit { get; protected init; }

            public event Action Changed;

            public virtual string Format<T>(T value, out bool ok, params string[] tags) where T : struct
            {
                ok = tags != null;
                Changed?.Invoke();
                return value.ToString();
            }

            internal void InternalHelper()
            {
            }

            private protected void PrivateProtectedHelper()
            {
            }

            private void PrivateHelper()
            {
            }
        }

        private sealed class FixtureDerived : FixtureBase
        {
            public override string Format<T>(T value, out bool ok, params string[] tags)
            {
                ok = true;
                return base.Format(value, out _, tags);
            }
        }

        private enum FixtureEnum
        {
            First = 0,
            Second = 5,
        }

        private readonly struct FixtureStruct : IEquatable<FixtureStruct>
        {
            public int Value { get; }

            public FixtureStruct(int value)
            {
                Value = value;
            }

            public bool Equals(FixtureStruct other) => Value == other.Value;

            public override bool Equals(object obj) => obj is FixtureStruct other && Equals(other);

            public override int GetHashCode() => Value.GetHashCode();

            public static bool operator ==(FixtureStruct left, FixtureStruct right) => left.Equals(right);

            public static bool operator !=(FixtureStruct left, FixtureStruct right) => !left.Equals(right);
        }

        private delegate void FixtureDelegate<in TInput>(TInput input);

        private delegate ref readonly int FixtureRefReadOnlyDelegate();

        private sealed class FixtureInitAndRef
        {
            public string InitOnlyName { get; init; }

            public ref int RefValue => ref _value;

            public ref readonly int RefReadOnlyValue => ref _value;

            public ref int GetRefValue() => ref _value;

            public ref readonly int GetRefReadOnlyValue() => ref _value;

            private int _value = 1;
        }

        private sealed class FixtureGenericOuter<T> where T : class
        {
            public sealed class Inner
            {
                public T Value { get; }
            }

            public sealed class GenericInner<U> where U : struct
            {
                public U Key { get; }
            }

            public delegate void NestedDelegate<in U>(T outer, U inner) where U : IDisposable;
        }

        private const string BaselineFileName = "PublicApiBaseline.txt";

        private static readonly Assembly[] TargetAssemblies =
        {
            typeof(IStreamVideoClient).Assembly,
            typeof(StreamDependenciesFactory).Assembly,
        };

        private static readonly Dictionary<Type, string> PrimitiveAliases = new Dictionary<Type, string>
        {
            { typeof(void), "void" },
            { typeof(bool), "bool" },
            { typeof(byte), "byte" },
            { typeof(sbyte), "sbyte" },
            { typeof(short), "short" },
            { typeof(ushort), "ushort" },
            { typeof(int), "int" },
            { typeof(uint), "uint" },
            { typeof(long), "long" },
            { typeof(ulong), "ulong" },
            { typeof(float), "float" },
            { typeof(double), "double" },
            { typeof(decimal), "decimal" },
            { typeof(char), "char" },
            { typeof(string), "string" },
            { typeof(object), "object" },
        };

        private static readonly Dictionary<string, string> OperatorSymbols = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "op_Equality", "==" },
            { "op_Inequality", "!=" },
            { "op_GreaterThan", ">" },
            { "op_LessThan", "<" },
            { "op_GreaterThanOrEqual", ">=" },
            { "op_LessThanOrEqual", "<=" },
            { "op_Addition", "+" },
            { "op_Subtraction", "-" },
            { "op_Multiply", "*" },
            { "op_Division", "/" },
            { "op_Modulus", "%" },
            { "op_UnaryPlus", "+" },
            { "op_UnaryNegation", "-" },
            { "op_LogicalNot", "!" },
            { "op_OnesComplement", "~" },
            { "op_Increment", "++" },
            { "op_Decrement", "--" },
            { "op_True", "true" },
            { "op_False", "false" },
            { "op_BitwiseAnd", "&" },
            { "op_BitwiseOr", "|" },
            { "op_ExclusiveOr", "^" },
            { "op_LeftShift", "<<" },
            { "op_RightShift", ">>" },
        };
    }
}

#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
#endif
#endif
