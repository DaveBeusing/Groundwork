using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12;

/// <summary>Compiles the code of a renderer stop before the first handoff between two renderers needs it.</summary>
/// <remarks>
/// The first stop of a process otherwise compiles more than 200 methods while no frame can be presented.
/// The walk follows direct calls from the stop into this engine and its native bindings. Calls through interfaces
/// and delegates are not followed. A method that is missed compiles on first use as before.
/// </remarks>
internal static class RendererStopPreparation
{
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
        BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly string[] Roots = ["StopAsync", "SettleOwner", "Finish"];
    private static int _started;

    internal static void Start()
    {
        if (RuntimeFeature.IsDynamicCodeCompiled && Interlocked.Exchange(ref _started, 1) == 0)
            _ = Task.Run(static () => Prepare(FindMethods()));
    }

    internal static void Prepare(IEnumerable<MethodBase> methods)
    {
        foreach (var method in methods)
        {
            try
            {
                var type = method.DeclaringType!.GetGenericArguments();
                var own = method.IsGenericMethod ? method.GetGenericArguments() : [];
                if (type.Length + own.Length == 0)
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                else
                    RuntimeHelpers.PrepareMethod(method.MethodHandle, [.. type.Concat(own).Select(static argument => argument.TypeHandle)]);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Preparation is optional. The first call reports a real failure.
            }
        }
    }

    internal static IReadOnlyCollection<MethodBase> FindMethods()
    {
        var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(static field => (OpCode)field.GetValue(null)!).ToDictionary(static code => code.Value);
        var found = new HashSet<MethodBase>();
        var pending = new Queue<MethodBase>();
        foreach (var root in typeof(D3D12Renderer).GetMethods(Declared).Where(static method => Roots.Contains(method.Name)))
            Add(root);
        while (pending.TryDequeue(out var method))
        {
            foreach (var token in ReadCalls(method.GetMethodBody()?.GetILAsByteArray() ?? [], opcodes))
            {
                try
                {
                    Add(method.Module.ResolveMethod(token, method.DeclaringType!.GetGenericArguments(),
                        method.IsGenericMethod ? method.GetGenericArguments() : null));
                }
                catch (Exception error) when (error is ArgumentException or TypeLoadException or MissingMethodException or IOException)
                {
                    // An unresolved call compiles on first use.
                }
            }
        }
        return found;

        void Add(MethodBase? method)
        {
            if (method is not { IsAbstract: false, ContainsGenericParameters: false, DeclaringType: { } type } ||
                !IsOwned(method, type) || !found.Add(method))
                return;
            pending.Enqueue(method);
            if (method.GetCustomAttribute<StateMachineAttribute>() is { StateMachineType: { ContainsGenericParameters: false } machine })
                foreach (var step in machine.GetMethods(Declared))
                    Add(step);
        }
    }

    // Framework code ships compiled, except where it is instantiated over a value type of ours.
    private static bool IsOwned(MethodBase method, Type type) => IsOwned(type.Assembly) ||
        type.GetGenericArguments().Concat(method.IsGenericMethod ? method.GetGenericArguments() : [])
            .Any(static argument => argument.IsValueType && IsOwned(argument.Assembly));

    private static bool IsOwned(Assembly assembly) => assembly.GetName().Name is { } name &&
        (name.StartsWith("Groundwork.", StringComparison.Ordinal) || name.StartsWith("TerraFX.", StringComparison.Ordinal));

    private static List<int> ReadCalls(byte[] il, Dictionary<short, OpCode> opcodes)
    {
        var calls = new List<int>();
        for (var at = 0; at < il.Length;)
        {
            short value = il[at++];
            if (value == 0xfe)
                value = unchecked((short)(0xfe00 | il[at++]));
            var operand = opcodes[value].OperandType;
            if (operand == OperandType.InlineMethod)
                calls.Add(BitConverter.ToInt32(il, at));
            at += operand switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
                _ => 4,
            };
        }
        return calls;
    }
}
