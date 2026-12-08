using System.Text;

namespace SoDecompiler.Services;

public static class CppDemangler
{
    public static string Demangle(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !name.StartsWith("_Z", StringComparison.Ordinal))
        {
            return name;
        }

        string? special = name switch
        {
            "_ZdlPv" => "operator delete(void*)",
            "_ZdaPv" => "operator delete[](void*)",
            "_Znwm" => "operator new(unsigned long)",
            "_Znam" => "operator new[](unsigned long)",
            "_ZSt9terminatev" => "std::terminate()",
            "_ZSt17__throw_bad_allocv" => "std::__throw_bad_alloc()",
            _ => null
        };
        if (special is not null)
        {
            return special;
        }

        try
        {
            int position = 2;
            string? nested = ParseNestedName(name, ref position);
            if (string.IsNullOrEmpty(nested))
            {
                return name;
            }

            if (nested.Contains("basic_string", StringComparison.Ordinal))
            {
                nested = nested.Contains("__n1", StringComparison.Ordinal)
                    ? "std::string"
                    : "std::basic_string";
            }

            if (position >= name.Length)
            {
                return nested;
            }

            string? ctorDtor = ParseCtorDtor(name, ref position, nested);
            if (ctorDtor is not null)
            {
                return ctorDtor;
            }

            var parameters = new List<string>();
            while (position < name.Length && parameters.Count < 12)
            {
                string? parameter = ParseType(name, ref position);
                if (string.IsNullOrEmpty(parameter))
                {
                    return nested;
                }

                if (parameter == "void" && parameters.Count == 0)
                {
                    return $"{nested}()";
                }

                parameters.Add(parameter);
            }

            return parameters.Count == 0
                ? nested
                : $"{nested}({string.Join(", ", parameters)})";
        }
        catch
        {
            return name;
        }
    }

    private static string? ParseNestedName(string name, ref int position)
    {
        if (position >= name.Length)
        {
            return null;
        }

        bool nested = name[position] == 'N';
        if (nested)
        {
            position++;
        }

        var parts = new List<string>();
        while (position < name.Length)
        {
            if (nested && name[position] == 'E')
            {
                position++;
                break;
            }

            if (name[position] == 'S' && position + 1 < name.Length && name[position + 1] == 't')
            {
                parts.Add("std");
                position += 2;
                continue;
            }

            if (!char.IsDigit(name[position]))
            {
                break;
            }

            int start = position;
            int length = 0;
            while (position < name.Length && char.IsDigit(name[position]))
            {
                length = (length * 10) + (name[position] - '0');
                position++;
                if (length > 4096)
                {
                    return null;
                }
            }

            if (length <= 0 || position + length > name.Length)
            {
                position = start;
                return null;
            }

            parts.Add(name.Substring(position, length));
            position += length;

            if (!nested && parts.Count > 0)
            {
                break;
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        parts.RemoveAll(part =>
            part.Length > 3 &&
            part.StartsWith("__n", StringComparison.Ordinal) &&
            part[3..].All(char.IsDigit));
        return string.Join("::", parts);
    }

    private static string? ParseCtorDtor(string name, ref int position, string nested)
    {
        if (position + 1 >= name.Length)
        {
            return null;
        }

        char kind = name[position];
        char variant = name[position + 1];
        if (kind is not ('C' or 'D') || variant is not ('0' or '1' or '2' or '3' or '4' or '5'))
        {
            return null;
        }

        position += 2;
        if (position < name.Length && name[position] == 'E')
        {
            position++;
        }

        string simpleName = nested.Contains("::", StringComparison.Ordinal)
            ? nested[(nested.LastIndexOf("::", StringComparison.Ordinal) + 2)..]
            : nested;
        string display = kind == 'C' ? simpleName : $"~{simpleName}";
        var parameters = new List<string>();
        while (position < name.Length && parameters.Count < 12)
        {
            string? parameter = ParseType(name, ref position);
            if (string.IsNullOrEmpty(parameter))
            {
                break;
            }

            if (parameter == "void")
            {
                break;
            }

            parameters.Add(parameter);
        }

        return $"{nested}::{display}({string.Join(", ", parameters)})";
    }

    private static string? ParseType(string name, ref int position)
    {
        if (position >= name.Length)
        {
            return null;
        }

        int constDepth = 0;
        int pointerDepth = 0;
        bool reference = false;
        bool rvalueReference = false;

        while (position < name.Length)
        {
            char current = name[position];
            if (current == 'K')
            {
                constDepth++;
                position++;
                continue;
            }

            if (current == 'P')
            {
                pointerDepth++;
                position++;
                continue;
            }

            if (current == 'R')
            {
                reference = true;
                position++;
                continue;
            }

            if (current == 'O')
            {
                rvalueReference = true;
                position++;
                continue;
            }

            break;
        }

        if (position >= name.Length)
        {
            return null;
        }

        string? baseType;
        char code = name[position];
        if (code == 'N')
        {
            position++;
            baseType = ParseNestedName(name, ref position);
        }
        else if (code == 'S' && position + 1 < name.Length && name[position + 1] == 't')
        {
            position += 2;
            baseType = "std::" + (ParseLengthPrefixed(name, ref position) ?? "");
        }
        else if (char.IsDigit(code))
        {
            baseType = ParseLengthPrefixed(name, ref position);
        }
        else
        {
            position++;
            baseType = code switch
            {
                'v' => "void",
                'b' => "bool",
                'c' => "char",
                'h' => "unsigned char",
                's' => "short",
                't' => "unsigned short",
                'i' => "int",
                'j' => "unsigned int",
                'l' => "long",
                'm' => "unsigned long",
                'x' => "long long",
                'y' => "unsigned long long",
                'f' => "float",
                'd' => "double",
                'e' => "long double",
                'w' => "wchar_t",
                'z' => "...",
                _ => null
            };
        }

        if (string.IsNullOrEmpty(baseType))
        {
            return null;
        }

        var builder = new StringBuilder();
        if (constDepth > 0)
        {
            builder.Append("const ");
        }

        builder.Append(baseType);
        builder.Append(new string('*', pointerDepth));
        if (reference)
        {
            builder.Append('&');
        }
        else if (rvalueReference)
        {
            builder.Append("&&");
        }

        return builder.ToString();
    }

    private static string? ParseLengthPrefixed(string name, ref int position)
    {
        int length = 0;
        int start = position;
        while (position < name.Length && char.IsDigit(name[position]))
        {
            length = (length * 10) + (name[position] - '0');
            position++;
            if (length > 4096)
            {
                position = start;
                return null;
            }
        }

        if (length <= 0 || position + length > name.Length)
        {
            position = start;
            return null;
        }

        string result = name.Substring(position, length);
        position += length;
        return result;
    }
}
