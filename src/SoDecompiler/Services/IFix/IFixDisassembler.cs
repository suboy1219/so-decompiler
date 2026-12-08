using System.Text;
using SoDecompiler.Models;

namespace SoDecompiler.Services;

public static class IFixDisassembler
{
    private static readonly HashSet<string> FieldOpcodes =
    [
        "Ldfld", "Ldflda", "Stfld", "Ldsfld", "Ldsflda", "Stsfld"
    ];

    private static readonly HashSet<string> TypeOpcodes =
    [
        "Ldtype", "Newarr", "Box", "Unbox", "Unbox_Any", "Castclass",
        "Isinst", "Initobj", "Sizeof", "Constrained"
    ];

    private static readonly HashSet<string> BranchOpcodes =
    [
        "Br", "Brfalse", "Brtrue", "Beq", "Bge", "Bgt", "Ble", "Blt",
        "Bne_Un", "Bge_Un", "Bgt_Un", "Ble_Un", "Blt_Un", "Leave"
    ];

    public static string Disassemble(
        IFixPatchBlock block,
        IFixMethodBody body,
        IFixMethodSignature? fixedMethod,
        IFixOpcodeProfile? profile)
    {
        var builder = new StringBuilder();
        builder.AppendLine("// IFix VM disassembly");
        builder.AppendLine($"// assembly: {block.AssemblyName}");
        builder.AppendLine($"// method:   {(fixedMethod is null ? InferBodyName(block, body) : fixedMethod.DisplayName)}");
        builder.AppendLine(
            $"// body:     #{body.Index}, {body.Instructions.Count} instructions, " +
            $"{body.ExceptionHandlers.Count} exception handlers");
        if (body.LocalsCount > 0 || body.MaxStack > 0)
        {
            builder.AppendLine($"// stack:    locals={body.LocalsCount}, maxStack={body.MaxStack}");
        }

        if (profile is null)
        {
            builder.AppendLine($"// 未找到 magic 0x{block.Magic:X16} 对应的内置指令表，无法解码操作码。");
            return builder.ToString();
        }

        builder.AppendLine();
        List<IFixInstruction> instructions = body.Instructions;
        var skipped = new HashSet<int>();
        for (int index = 0; index < instructions.Count; index++)
        {
            if (skipped.Contains(index))
            {
                continue;
            }

            IFixInstruction instruction = instructions[index];
            string name = profile.GetCodeName(instruction.Code);
            string operand = FormatOperand(
                name, instruction.Operand, instructions, index, block, profile, skipped);
            string line = $"IL_{index:X4}: {instruction.Code,3}  {name,-14} {operand}";
            builder.AppendLine(line.TrimEnd());
        }

        if (body.ExceptionHandlers.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("// exception handlers:");
            foreach (IFixExceptionHandler handler in body.ExceptionHandlers)
            {
                string type = handler.HandlerType switch
                {
                    0 => EntryType(block, handler.CatchTypeId),
                    1 => "filter",
                    2 => "finally",
                    4 => "fault",
                    _ => $"type {handler.HandlerType}"
                };
                builder.AppendLine(
                    $"//   {type} try=[IL_{handler.TryStart:X4}, IL_{handler.TryEnd:X4}) " +
                    $"handler=[IL_{handler.HandlerStart:X4}, IL_{handler.HandlerEnd:X4})");
            }
        }

        return builder.ToString();
    }

    public static string InferBodyName(IFixPatchBlock block, IFixMethodBody body)
    {
        if (body.Instructions.Count == 4 &&
            GetProfile(block) is { } profile &&
            profile.GetCodeName(body.Instructions[0].Code) == "StackSpace" &&
            profile.GetCodeName(body.Instructions[1].Code) == "Ldarg" &&
            body.Instructions[1].Operand == 0 &&
            profile.GetCodeName(body.Instructions[2].Code) == "Ldfld" &&
            profile.GetCodeName(body.Instructions[3].Code) == "Ret")
        {
            int fieldIndex = body.Instructions[2].Operand;
            if (fieldIndex >= 0 && fieldIndex < block.Fields.Count)
            {
                string fieldName = block.Fields[fieldIndex].Name;
                if (fieldName.StartsWith("<", StringComparison.Ordinal) &&
                    fieldName.EndsWith(">k__BackingField", StringComparison.Ordinal))
                {
                    fieldName = fieldName[1..^">k__BackingField".Length];
                }

                return $"get_{fieldName}";
            }
        }

        return $"method #{body.Index}";
    }

    private static string FormatOperand(
        string name,
        int operand,
        List<IFixInstruction> instructions,
        int index,
        IFixPatchBlock block,
        IFixOpcodeProfile profile,
        HashSet<int> skipped)
    {
        if (name == "StackSpace")
        {
            return $"locals={operand >> 16}, maxStack={operand & 0xFFFF}";
        }

        if (name is "Ldarg" or "Ldloc" or "Stloc" or "Ldarga" or "Starg" or "Ldloca")
        {
            return operand.ToString();
        }

        if (name == "Ldc_I4")
        {
            return operand.ToString();
        }

        if (name == "Ldc_I8")
        {
            if (index + 1 < instructions.Count)
            {
                long value = (uint)instructions[index + 1].Code |
                             ((long)(uint)instructions[index + 1].Operand << 32);
                skipped.Add(index + 1);
                return $"{value} (data slot IL_{index + 1:X4})";
            }

            return $"{operand} (missing data slot)";
        }

        if (name == "Ldc_R4")
        {
            return BitConverter.Int32BitsToSingle(operand).ToString("R");
        }

        if (name == "Ldc_R8")
        {
            if (index + 1 < instructions.Count)
            {
                long bits = (uint)instructions[index + 1].Code |
                            ((long)(uint)instructions[index + 1].Operand << 32);
                skipped.Add(index + 1);
                return $"{BitConverter.Int64BitsToDouble(bits):R} (data slot IL_{index + 1:X4})";
            }

            return $"{operand} (missing data slot)";
        }

        if (name == "Ldstr")
        {
            return operand >= 0 && operand < block.InternStrings.Count
                ? Quote(block.InternStrings[operand])
                : $"string[{operand}]";
        }

        if (name is "CallExtern" or "Newobj")
        {
            int methodIndex = operand & 0xFFFF;
            int argumentCount = operand >> 16;
            string method = methodIndex >= 0 && methodIndex < block.ExternMethods.Count
                ? block.ExternMethods[methodIndex].DisplayName
                : $"extern[{methodIndex}]";
            return $"{method}  (args={argumentCount}, id={methodIndex})";
        }

        if (name is "Call" or "Callvirt" or "Callvirtvirt")
        {
            int bodyIndex = operand & 0xFFFF;
            int argumentCount = operand >> 16;
            string method = bodyIndex >= 0 && bodyIndex < block.Methods.Count
                ? InferBodyName(block, block.Methods[bodyIndex])
                : $"method[{bodyIndex}]";
            return $"{method}  (args={argumentCount}, body={bodyIndex})";
        }

        if (name is "Jmp" or "Ldftn" or "Ldvirtftn")
        {
            int methodIndex = operand & 0xFFFF;
            string method = methodIndex >= 0 && methodIndex < block.ExternMethods.Count
                ? block.ExternMethods[methodIndex].DisplayName
                : $"method[{methodIndex}]";
            return method;
        }

        if (FieldOpcodes.Contains(name))
        {
            if (operand >= 0 && operand < block.Fields.Count)
            {
                return block.Fields[operand].DisplayName;
            }

            if (operand < 0 && name == "Ldsflda")
            {
                return $"cctor[{-operand - 1}]";
            }

            return $"field[{operand}]";
        }

        if (TypeOpcodes.Contains(name))
        {
            return operand >= 0 && operand < block.ExternTypes.Count
                ? block.ExternTypes[operand]
                : $"type[{operand}]";
        }

        if (BranchOpcodes.Contains(name))
        {
            return $"IL_{index + operand:X4}";
        }

        if (name == "Switch")
        {
            int count = operand;
            var targets = new List<string>();
            for (int item = 0; item < count; item++)
            {
                int slot = index + 1 + item / 2;
                if (slot >= instructions.Count)
                {
                    break;
                }

                int value = item % 2 == 0
                    ? instructions[slot].Code
                    : instructions[slot].Operand;
                targets.Add($"IL_{index + value:X4}");
                skipped.Add(slot);
            }

            return $"switch [{string.Join(", ", targets)}]";
        }

        return operand == 0 ? string.Empty : operand.ToString();
    }

    private static IFixOpcodeProfile? GetProfile(IFixPatchBlock block) =>
        IFixOpcodeProfile.Find(block.Magic);

    private static string EntryType(IFixPatchBlock block, int typeIndex) =>
        typeIndex >= 0 && typeIndex < block.ExternTypes.Count
            ? block.ExternTypes[typeIndex]
            : "catch";

    private static string Quote(string value) =>
        "\"" + value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal) + "\"";
}
