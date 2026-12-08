using System.Text.RegularExpressions;

namespace SoDecompiler.Models;

public sealed class IFixPatchResult
{
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public long FileSize { get; init; }
    public int Version { get; init; }
    public List<IFixPatchBlock> Blocks { get; init; } = [];
    public List<IFixMethodView> Methods { get; init; } = [];

    public int FixCount => Blocks.Sum(block => block.Fixes.Count);
    public int MethodBodyCount => Blocks.Sum(block => block.Methods.Count);
}

public sealed class IFixPatchBlock
{
    public ulong Magic { get; init; }
    public string ProfileName { get; init; } = string.Empty;
    public string AssemblyName { get; init; } = string.Empty;
    public string InterfaceBridge { get; init; } = string.Empty;
    public string WrappersManager { get; init; } = string.Empty;
    public List<string> ExternTypes { get; init; } = [];
    public List<IFixMethodBody> Methods { get; init; } = [];
    public List<IFixMethodSignature> ExternMethods { get; init; } = [];
    public List<string> InternStrings { get; init; } = [];
    public List<IFixFieldInfo> Fields { get; init; } = [];
    public List<IFixFixInfo> Fixes { get; init; } = [];
    public List<string> NewClasses { get; init; } = [];
}

public sealed class IFixMethodBody
{
    public int Index { get; init; }
    public int LocalsCount { get; init; }
    public int MaxStack { get; init; }
    public List<IFixInstruction> Instructions { get; init; } = [];
    public List<IFixExceptionHandler> ExceptionHandlers { get; init; } = [];
}

public readonly record struct IFixInstruction(int Code, int Operand);

public sealed record IFixExceptionHandler(
    int HandlerType,
    int CatchTypeId,
    int TryStart,
    int TryEnd,
    int HandlerStart,
    int HandlerEnd);

public sealed class IFixMethodSignature
{
    public bool IsGenericInstance { get; init; }
    public int GenericArgumentCount { get; init; }
    public string DeclaringType { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public List<string> ParameterTypes { get; init; } = [];

    public string DisplayName =>
        $"{DeclaringType}.{Name}({string.Join(", ", ParameterTypes)})";
}

public sealed class IFixFieldInfo
{
    public bool IsNew { get; init; }
    public string DeclaringType { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? FieldType { get; init; }
    public int MethodId { get; init; }

    public string DisplayName => $"{DeclaringType}.{Name}";
}

public sealed class IFixFixInfo
{
    public IFixMethodSignature Method { get; init; } = new();
    public int MethodId { get; init; }
}

public sealed class IFixMethodView
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Disassembly { get; init; } = string.Empty;
    public string PseudoCode { get; init; } = string.Empty;
    public bool IsFixed { get; init; }
}

public static partial class IFixTypeFormatter
{
    private static readonly Regex AssemblySuffix = new(
        @",\s*[^,\[\]]+,\s*Version=[^,\]]*,\s*Culture=[^,\]]*,\s*PublicKeyToken=[^,\]]*",
        RegexOptions.Compiled);

    private static readonly Regex GenericType = new(
        @"^(?<base>[^\[\]]+)`(?<arity>\d+)\[\[(?<args>.*)\]\]$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    public static string Shorten(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        string result = AssemblySuffix.Replace(name, string.Empty);
        Match match = GenericType.Match(result);
        if (match.Success)
        {
            var arguments = SplitGenericArguments(match.Groups["args"].Value)
                .Select(Shorten);
            return $"{match.Groups["base"].Value}<{string.Join(", ", arguments)}>";
        }

        return MapPrimitive(result);
    }

    private static IEnumerable<string> SplitGenericArguments(string value)
    {
        int depth = 0;
        int start = 0;
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (character == '[')
            {
                depth++;
            }
            else if (character == ']')
            {
                depth--;
            }
            else if (character == ',' && depth == -1)
            {
                yield return TrimBrackets(value[start..index]);
                start = index + 1;
            }
        }

        yield return TrimBrackets(value[start..]);
    }

    private static string TrimBrackets(string value) => value.Trim().Trim('[', ']');

    private static string MapPrimitive(string name) => name switch
    {
        "System.Void" => "void",
        "System.Boolean" => "bool",
        "System.Byte" => "byte",
        "System.SByte" => "sbyte",
        "System.Int16" => "short",
        "System.UInt16" => "ushort",
        "System.Int32" => "int",
        "System.UInt32" => "uint",
        "System.Int64" => "long",
        "System.UInt64" => "ulong",
        "System.Single" => "float",
        "System.Double" => "double",
        "System.Char" => "char",
        "System.String" => "string",
        "System.Object" => "object",
        _ => name
    };
}
