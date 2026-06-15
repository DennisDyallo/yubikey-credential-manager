using System.Collections;
using System.Reflection;
using Yubico.YubiKit.Core.Interfaces;

namespace YubiKeyCredentialManager;

internal static class YubiKitReflection
{
    public static async Task<object?> InvokeExtensionAsync(
        string assemblyName,
        string typeName,
        string methodName,
        IYubiKey key,
        CancellationToken cancellationToken,
        params object?[] leadingArguments)
    {
        var type = Assembly.Load(assemblyName).GetType(typeName, throwOnError: true)!;
        var arguments = new object?[1 + leadingArguments.Length + 1];
        arguments[0] = key;
        Array.Copy(leadingArguments, 0, arguments, 1, leadingArguments.Length);
        arguments[^1] = cancellationToken;

        var method = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == methodName)
            .First(m => ParametersFit(m.GetParameters(), arguments));

        return await AwaitResultAsync(method.Invoke(null, arguments));
    }

    public static async Task<object?> InvokeInstanceAsync(object instance, string methodName, CancellationToken cancellationToken, params object?[] leadingArguments)
    {
        var arguments = new object?[leadingArguments.Length + 1];
        Array.Copy(leadingArguments, 0, arguments, 0, leadingArguments.Length);
        arguments[^1] = cancellationToken;

        var method = instance.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == methodName)
            .First(m => ParametersFit(m.GetParameters(), arguments));

        return await AwaitResultAsync(method.Invoke(instance, arguments));
    }

    public static object? Property(object? source, string propertyName) =>
        source?.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance)?.GetValue(source);

    public static string JoinEnumerable(object? source)
    {
        if (source is null)
        {
            return "Unavailable";
        }

        if (source is string text)
        {
            return text;
        }

        if (source is IEnumerable enumerable)
        {
            return string.Join(", ", enumerable.Cast<object>().Select(v => v.ToString()).Where(v => !string.IsNullOrWhiteSpace(v)));
        }

        return source.ToString() ?? "Unavailable";
    }

    public static async Task DisposeIfNeededAsync(object? instance)
    {
        switch (instance)
        {
            case null:
                return;
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync();
                return;
            case IDisposable disposable:
                disposable.Dispose();
                return;
        }
    }

    private static bool ParametersFit(ParameterInfo[] parameters, object?[] arguments)
    {
        if (parameters.Length != arguments.Length)
        {
            return false;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            if (arguments[i] is null)
            {
                continue;
            }

            if (!parameters[i].ParameterType.IsInstanceOfType(arguments[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<object?> AwaitResultAsync(object? value)
    {
        if (value is not Task task)
        {
            return value;
        }

        await task.ConfigureAwait(false);
        var resultProperty = task.GetType().GetProperty("Result", BindingFlags.Public | BindingFlags.Instance);
        return resultProperty?.GetValue(task);
    }
}

