using System.Text;
using SoDecompiler.Models;

namespace SoDecompiler.Services;

public static class IFixPseudoDecompiler
{
    private static readonly Dictionary<string, string> BinaryOperators = new()
    {
        ["Add"] = "+",
        ["Sub"] = "-",
        ["Mul"] = "*",
        ["Div"] = "/",
        ["Div_Un"] = "/",
        ["Rem"] = "%",
        ["Rem_Un"] = "%",
        ["And"] = "&",
        ["Or"] = "|",
        ["Xor"] = "^",
        ["Shl"] = "<<",
        ["Shr"] = ">>",
        ["Shr_Un"] = ">>",
        ["Ceq"] = "==",
        ["Cgt"] = ">",
        ["Cgt_Un"] = ">",
        ["Clt"] = "<",
        ["Clt_Un"] = "<"
    };

    private static readonly HashSet<string> BranchOpcodes =
    [
        "Br", "Brfalse", "Brtrue", "Beq", "Bge", "Bgt", "Ble", "Blt",
        "Bne_Un", "Bge_Un", "Bgt_Un", "Ble_Un", "Blt_Un", "Leave"
    ];

    public static string Generate(
        IFixPatchBlock block,
        IFixMethodBody method,
        IFixMethodSignature? fixedMethod,
        IFixOpcodeProfile? profile)
    {
        if (profile is null)
        {
            return "// 未找到匹配的 IFix 指令表，无法生成伪代码。";
        }

        var context = new Context(block, method, fixedMethod, profile);
        return context.Build();
    }

    private sealed class Context
    {
        private readonly IFixPatchBlock _block;
        private readonly IFixMethodBody _method;
        private readonly IFixMethodSignature? _fixedMethod;
        private readonly IFixOpcodeProfile _profile;
        private readonly List<IFixInstruction> _instructions;
        private readonly HashSet<int> _skipped = [];
        private readonly HashSet<int> _labels = [];
        private readonly List<Value> _stack = [];
        private readonly List<string> _lines = [];
        private readonly HashSet<int> _declaredLocals = [];
        private readonly int _parameterCount;
        private int _tempIndex;

        public Context(
            IFixPatchBlock block,
            IFixMethodBody method,
            IFixMethodSignature? fixedMethod,
            IFixOpcodeProfile profile)
        {
            _block = block;
            _method = method;
            _fixedMethod = fixedMethod;
            _profile = profile;
            _instructions = method.Instructions;
            _parameterCount = fixedMethod?.ParameterTypes.Count ?? InferParameterCount();
            CollectLabels();
        }

        public string Build()
        {
            var builder = new StringBuilder();
            Run();
            builder.AppendLine("// 启发式伪 C#，仅用于阅读。");
            builder.AppendLine("// 补丁未记录返回类型和局部变量类型，因此统一用 object 表示。");
            builder.AppendLine($"// assembly: {_block.AssemblyName}");
            builder.AppendLine(
                $"// method:   {(_fixedMethod is null ? IFixDisassembler.InferBodyName(_block, _method) : _fixedMethod.DisplayName)}");
            builder.AppendLine();
            builder.AppendLine(BuildMethodHeader());
            builder.AppendLine("{");
            foreach (string line in _lines)
            {
                builder.AppendLine(line.Length == 0 ? string.Empty : $"    {line}");
            }

            if (_stack.Count > 0)
            {
                builder.AppendLine("    // 未消费的栈值：");
                while (_stack.Count > 0)
                {
                    Value value = Pop();
                    builder.AppendLine($"    // {value.Text}");
                }
            }

            builder.AppendLine("}");
            return builder.ToString();
        }

        private void CollectLabels()
        {
            for (int index = 0; index < _instructions.Count; index++)
            {
                IFixInstruction instruction = _instructions[index];
                string name = _profile.GetCodeName(instruction.Code);
                if (BranchOpcodes.Contains(name))
                {
                    _labels.Add(index + instruction.Operand);
                }
                else if (name == "Switch")
                {
                    int count = instruction.Operand;
                    for (int item = 0; item < count; item++)
                    {
                        int slot = index + 1 + item / 2;
                        if (slot >= _instructions.Count)
                        {
                            break;
                        }

                        int value = item % 2 == 0
                            ? _instructions[slot].Code
                            : _instructions[slot].Operand;
                        _labels.Add(index + value);
                    }
                }
            }
        }

        private string BuildMethodHeader()
        {
            string declaringType = _fixedMethod?.DeclaringType ?? InferDeclaringType();
            string name = _fixedMethod?.Name ?? InferMethodName();
            var parameters = new List<string>();
            for (int index = 0; index < _parameterCount; index++)
            {
                string type = _fixedMethod is not null && index < _fixedMethod.ParameterTypes.Count
                    ? _fixedMethod.ParameterTypes[index]
                    : "object";
                parameters.Add($"{type} arg{index}");
            }

            if (name == ".ctor")
            {
                return $"public {declaringType}({string.Join(", ", parameters)}) // 构造函数";
            }

            if (name == ".cctor")
            {
                return $"static {declaringType}() // 静态构造函数";
            }

            return $"public static object {name}({string.Join(", ", parameters)})";
        }

        private string InferMethodName()
        {
            string name = IFixDisassembler.InferBodyName(_block, _method);
            return name.StartsWith("method #", StringComparison.Ordinal)
                ? $"method{_method.Index}"
                : name;
        }

        private string InferDeclaringType()
        {
            int fieldIndex = GetGetterFieldIndex();
            if (fieldIndex >= 0 && fieldIndex < _block.Fields.Count)
            {
                return _block.Fields[fieldIndex].DeclaringType;
            }

            return _block.AssemblyName;
        }

        private int GetGetterFieldIndex()
        {
            if (_method.Instructions.Count == 4 &&
                _profile.GetCodeName(_method.Instructions[0].Code) == "StackSpace" &&
                _profile.GetCodeName(_method.Instructions[1].Code) == "Ldarg" &&
                _method.Instructions[1].Operand == 0 &&
                _profile.GetCodeName(_method.Instructions[2].Code) == "Ldfld" &&
                _profile.GetCodeName(_method.Instructions[3].Code) == "Ret")
            {
                return _method.Instructions[2].Operand;
            }

            return -1;
        }

        private int InferParameterCount()
        {
            int max = -1;
            foreach (IFixInstruction instruction in _instructions)
            {
                if (_profile.GetCodeName(instruction.Code) == "Ldarg")
                {
                    max = Math.Max(max, instruction.Operand);
                }
            }

            return max + 1;
        }

        public void Run()
        {
            for (int index = 0; index < _instructions.Count; index++)
            {
                if (_skipped.Contains(index))
                {
                    continue;
                }

                if (_labels.Contains(index))
                {
                    _lines.Add($"IL_{index:X4}:");
                }

                IFixInstruction instruction = _instructions[index];
                string name = _profile.GetCodeName(instruction.Code);

                switch (name)
                {
                    case "Nop":
                    case "Break":
                        break;
                    case "StackSpace":
                        break;
                    case "Ldarg":
                        _stack.Add(new Value($"arg{instruction.Operand}"));
                        break;
                    case "Ldloc":
                        EnsureLocal(instruction.Operand);
                        _stack.Add(new Value($"local{instruction.Operand}"));
                        break;
                    case "Stloc":
                        AssignLocal(instruction.Operand, Pop());
                        break;
                    case "Ldarga":
                    case "Ldloca":
                        _stack.Add(new Value($"ref {(name == "Ldarga" ? "arg" : "local")}{instruction.Operand}"));
                        break;
                    case "Starg":
                        AddAssignment($"arg{instruction.Operand}", Pop());
                        break;
                    case "Ldc_I4":
                        _stack.Add(new Value(instruction.Operand.ToString()));
                        break;
                    case "Ldc_I8":
                        _stack.Add(new Value(ReadInt64(index).ToString()));
                        break;
                    case "Ldc_R4":
                        _stack.Add(new Value(
                            BitConverter.Int32BitsToSingle(instruction.Operand).ToString("R") + "f"));
                        break;
                    case "Ldc_R8":
                        _stack.Add(new Value(ReadDouble(index).ToString("R")));
                        break;
                    case "Ldnull":
                        _stack.Add(new Value("null"));
                        break;
                    case "Ldstr":
                        _stack.Add(new Value(Quote(ReadString(instruction.Operand))));
                        break;
                    case "Ldsfld":
                    case "Ldsflda":
                        _stack.Add(new Value(ReadField(instruction.Operand, staticField: true)));
                        break;
                    case "Ldfld":
                    case "Ldflda":
                        _stack.Add(new Value($"{Pop().Text}.{ReadFieldName(instruction.Operand)}"));
                        break;
                    case "Stfld":
                    {
                        Value value = Pop();
                        Value target = Pop();
                        _lines.Add($"{target.Text}.{ReadFieldName(instruction.Operand)} = {value.Text};");
                        break;
                    }
                    case "CallExtern":
                    case "Newobj":
                        CompileExternCall(name, instruction.Operand, index);
                        break;
                    case "Call":
                    case "Callvirt":
                    case "Callvirtvirt":
                        CompileBodyCall(name, instruction.Operand, index);
                        break;
                    case "Pop":
                    {
                        Value value = Pop();
                        _lines.Add(value.IsCall ? $"{value.Text};" : $"_ = {value.Text};");
                        break;
                    }
                    case "Dup":
                        if (_stack.Count > 0)
                        {
                            _stack.Add(_stack[^1]);
                        }
                        break;
                    case "Ret":
                        EmitReturn(instruction.Operand != 0);
                        break;
                    case "Br":
                        _lines.Add($"goto IL_{index + instruction.Operand:X4};");
                        break;
                    case "Brtrue":
                        EmitConditionalBranch(index, instruction.Operand, jumpIfTrue: true);
                        break;
                    case "Brfalse":
                        EmitConditionalBranch(index, instruction.Operand, jumpIfTrue: false);
                        break;
                    case "Beq":
                    case "Bge":
                    case "Bgt":
                    case "Ble":
                    case "Blt":
                    case "Bne_Un":
                    case "Bge_Un":
                    case "Bgt_Un":
                    case "Ble_Un":
                    case "Blt_Un":
                        EmitComparisonBranch(name, index, instruction.Operand);
                        break;
                    case "Switch":
                        EmitSwitch(index, instruction.Operand);
                        break;
                    case "Add":
                    case "Sub":
                    case "Mul":
                    case "Div":
                    case "Div_Un":
                    case "Rem":
                    case "Rem_Un":
                    case "And":
                    case "Or":
                    case "Xor":
                    case "Shl":
                    case "Shr":
                    case "Shr_Un":
                    case "Ceq":
                    case "Cgt":
                    case "Cgt_Un":
                    case "Clt":
                    case "Clt_Un":
                        EmitBinaryOperator(name);
                        break;
                    case "Neg":
                        _stack.Add(new Value($"(-{Pop().Text})"));
                        break;
                    case "Not":
                        _stack.Add(new Value($"(~{Pop().Text})"));
                        break;
                    case "Newarr":
                    {
                        Value length = Pop();
                        string expression = $"new {ReadType(instruction.Operand)}[{length.Text}]";
                        bool nextIsDup =
                            index + 1 < _instructions.Count &&
                            _profile.GetCodeName(_instructions[index + 1].Code) == "Dup";
                        if (nextIsDup)
                        {
                            string array = $"array{_tempIndex++}";
                            _lines.Add($"var {array} = {expression};");
                            _stack.Add(new Value(array));
                        }
                        else
                        {
                            _stack.Add(new Value(expression));
                        }
                        break;
                    }
                    case "Ldlen":
                        _stack.Add(new Value($"{Pop().Text}.Length"));
                        break;
                    case "Ldelem_I1":
                    case "Ldelem_U1":
                    case "Ldelem_I2":
                    case "Ldelem_U2":
                    case "Ldelem_I4":
                    case "Ldelem_U4":
                    case "Ldelem_I8":
                    case "Ldelem_I":
                    case "Ldelem_R4":
                    case "Ldelem_R8":
                    case "Ldelem_Ref":
                    case "Ldelem_Any":
                    {
                        Value indexValue = Pop();
                        Value array = Pop();
                        _stack.Add(new Value($"{array.Text}[{indexValue.Text}]"));
                        break;
                    }
                    case "Stelem_I":
                    case "Stelem_I1":
                    case "Stelem_I2":
                    case "Stelem_I4":
                    case "Stelem_I8":
                    case "Stelem_R4":
                    case "Stelem_R8":
                    case "Stelem_Ref":
                    case "Stelem_Any":
                    {
                        Value value = Pop();
                        Value indexValue = Pop();
                        Value array = Pop();
                        _lines.Add($"{array.Text}[{indexValue.Text}] = {value.Text};");
                        break;
                    }
                    case "Castclass":
                        _stack.Add(new Value($"({ReadType(instruction.Operand)}){Pop().Text}"));
                        break;
                    case "Isinst":
                        _stack.Add(new Value($"({Pop().Text} as {ReadType(instruction.Operand)})"));
                        break;
                    case "Box":
                        _stack.Add(Pop());
                        break;
                    case "Unbox":
                    case "Unbox_Any":
                        _stack.Add(new Value($"({ReadType(instruction.Operand)}){Pop().Text}"));
                        break;
                    default:
                        _lines.Add($"// TODO: {name} {instruction.Operand}");
                        break;
                }
            }
        }

        private void CompileExternCall(string opcode, int operand, int index)
        {
            int methodIndex = operand & 0xFFFF;
            int argumentCount = operand >> 16;
            if (methodIndex < 0 || methodIndex >= _block.ExternMethods.Count)
            {
                _stack.Add(new Value($"extern{methodIndex}()", isCall: true));
                return;
            }

            IFixMethodSignature method = _block.ExternMethods[methodIndex];
            var arguments = PopArguments(argumentCount);
            if (opcode == "Newobj")
            {
                AddCallValue(
                    $"new {method.DeclaringType}({string.Join(", ", arguments.Select(value => value.Text))})",
                    index);
                return;
            }

            bool instance = argumentCount == method.ParameterTypes.Count + 1;
            string receiver = instance && arguments.Count > 0 ? arguments[0].Text : method.DeclaringType;
            var callArguments = instance && arguments.Count > 0 ? arguments.Skip(1).ToList() : arguments;

            if (method.Name.StartsWith("get_", StringComparison.Ordinal) && callArguments.Count == 0)
            {
                _stack.Add(new Value(
                    instance ? $"{receiver}.{method.Name[4..]}" : $"{method.DeclaringType}.{method.Name[4..]}"));
                return;
            }

            if (method.Name == "set_Item" && instance && callArguments.Count == 2)
            {
                _lines.Add($"{receiver}[{callArguments[0].Text}] = {callArguments[1].Text};");
                return;
            }

            if (method.Name.StartsWith("set_", StringComparison.Ordinal) &&
                instance &&
                callArguments.Count == 1)
            {
                _lines.Add($"{receiver}.{method.Name[4..]} = {callArguments[0].Text};");
                return;
            }

            string call = instance
                ? $"{receiver}.{method.Name}({string.Join(", ", callArguments.Select(value => value.Text))})"
                : $"{method.DeclaringType}.{method.Name}({string.Join(", ", callArguments.Select(value => value.Text))})";
            AddCallValue(call, index);
        }

        private void CompileBodyCall(string opcode, int operand, int index)
        {
            int bodyIndex = operand & 0xFFFF;
            int argumentCount = operand >> 16;
            var arguments = PopArguments(argumentCount);
            if (bodyIndex >= 0 && bodyIndex < _block.Methods.Count)
            {
                IFixMethodBody body = _block.Methods[bodyIndex];
                string name = IFixDisassembler.InferBodyName(_block, body);
                if (name.StartsWith("get_", StringComparison.Ordinal) && arguments.Count > 0)
                {
                    _stack.Add(new Value($"{arguments[0].Text}.{name[4..]}"));
                    return;
                }
            }

            string call = $"method{bodyIndex}({string.Join(", ", arguments.Select(value => value.Text))})";
            AddCallValue(call, index);
        }

        private void AddCallValue(string text, int index)
        {
            if (ShouldEmitCallAsStatement(index))
            {
                _lines.Add($"{text};");
            }
            else
            {
                _stack.Add(new Value(text, isCall: true));
            }
        }

        private bool ShouldEmitCallAsStatement(int index)
        {
            int cursor = index + 1;
            int loaded = 0;
            while (cursor < _instructions.Count)
            {
                string name = _profile.GetCodeName(_instructions[cursor].Code);
                if (!IsLoadOpcode(name))
                {
                    break;
                }

                loaded++;
                cursor += name is "Ldc_I8" or "Ldc_R8" ? 2 : 1;
            }

            if (cursor >= _instructions.Count)
            {
                return true;
            }

            IFixInstruction next = _instructions[cursor];
            string nextName = _profile.GetCodeName(next.Code);
            if (nextName is "CallExtern" or "Call" or "Callvirt" or "Callvirtvirt" or "Newobj")
            {
                return loaded >= (next.Operand >> 16);
            }

            if (nextName == "Ret")
            {
                return next.Operand == 0 || loaded > 0;
            }

            if (nextName == "Br")
            {
                return true;
            }

            return loaded > 0;
        }

        private static bool IsLoadOpcode(string name) =>
            name is "Ldarg" or "Ldloc" or "Ldsfld" or "Ldsflda" or "Ldarga"
                or "Ldloca" or "Ldc_I4" or "Ldc_I8" or "Ldc_R4" or "Ldc_R8"
                or "Ldnull" or "Ldstr";

        private void EmitBinaryOperator(string name)
        {
            Value right = Pop();
            Value left = Pop();
            _stack.Add(new Value($"({left.Text} {BinaryOperators[name]} {right.Text})"));
        }

        private void EmitComparisonBranch(string name, int index, int operand)
        {
            Value right = Pop();
            Value left = Pop();
            string op = name switch
            {
                "Beq" => "==",
                "Bge" or "Bge_Un" => ">=",
                "Bgt" or "Bgt_Un" => ">",
                "Ble" or "Ble_Un" => "<=",
                "Blt" or "Blt_Un" => "<",
                "Bne_Un" => "!=",
                _ => "?"
            };
            _lines.Add($"if ({left.Text} {op} {right.Text}) goto IL_{index + operand:X4};");
        }

        private void EmitConditionalBranch(int index, int offset, bool jumpIfTrue)
        {
            int target = index + offset;
            if (IsEarlyReturn(index, target))
            {
                Value condition = Pop();
                _lines.Add(jumpIfTrue
                    ? $"if (!({condition.Text})) return null;"
                    : $"if ({condition.Text}) return null;");
                _skipped.Add(index + 1);
                _skipped.Add(index + 2);
                return;
            }

            Value value = Pop();
            _lines.Add(jumpIfTrue
                ? $"if ({value.Text}) goto IL_{target:X4};"
                : $"if (!({value.Text})) goto IL_{target:X4};");
        }

        private bool IsEarlyReturn(int index, int target)
        {
            if (target != index + 3 || index + 2 >= _instructions.Count)
            {
                return false;
            }

            return _profile.GetCodeName(_instructions[index + 1].Code) == "Ldnull" &&
                   _profile.GetCodeName(_instructions[index + 2].Code) == "Ret";
        }

        private void EmitSwitch(int index, int count)
        {
            Value value = Pop();
            var targets = new List<string>();
            for (int item = 0; item < count; item++)
            {
                int slot = index + 1 + item / 2;
                if (slot >= _instructions.Count)
                {
                    break;
                }

                int offset = item % 2 == 0
                    ? _instructions[slot].Code
                    : _instructions[slot].Operand;
                targets.Add($"IL_{index + offset:X4}");
                _skipped.Add(slot);
            }

            _lines.Add($"switch ({value.Text})");
            _lines.Add("{");
            for (int item = 0; item < targets.Count; item++)
            {
                _lines.Add($"    case {item}: goto {targets[item]};");
            }

            _lines.Add("}");
        }

        private void EmitReturn(bool hasValue)
        {
            if (hasValue && _stack.Count > 0)
            {
                Value value = Pop();
                _lines.Add($"return {value.Text};");
            }
            else
            {
                _lines.Add("return;");
            }

            while (_stack.Count > 0)
            {
                Value value = Pop();
                _lines.Add(value.IsCall ? $"{value.Text};" : $"_ = {value.Text};");
            }
        }

        private void EnsureLocal(int index)
        {
            if (_declaredLocals.Add(index))
            {
                _lines.Add($"object local{index} = null;");
            }
        }

        private void AssignLocal(int index, Value value)
        {
            if (_declaredLocals.Add(index))
            {
                _lines.Add($"object local{index} = {value.Text};");
            }
            else
            {
                _lines.Add($"local{index} = {value.Text};");
            }
        }

        private void AddAssignment(string target, Value value)
        {
            _lines.Add($"{target} = {value.Text};");
        }

        private List<Value> PopArguments(int count)
        {
            var values = new List<Value>(Math.Max(0, count));
            for (int index = 0; index < count; index++)
            {
                values.Add(Pop());
            }

            values.Reverse();
            return values;
        }

        private Value Pop()
        {
            if (_stack.Count == 0)
            {
                return new Value("<stack-empty>");
            }

            Value value = _stack[^1];
            _stack.RemoveAt(_stack.Count - 1);
            return value;
        }

        private long ReadInt64(int index)
        {
            if (index + 1 >= _instructions.Count)
            {
                return 0;
            }

            long value = (uint)_instructions[index + 1].Code |
                         ((long)(uint)_instructions[index + 1].Operand << 32);
            _skipped.Add(index + 1);
            return value;
        }

        private double ReadDouble(int index)
        {
            if (index + 1 >= _instructions.Count)
            {
                return 0;
            }

            long bits = (uint)_instructions[index + 1].Code |
                        ((long)(uint)_instructions[index + 1].Operand << 32);
            _skipped.Add(index + 1);
            return BitConverter.Int64BitsToDouble(bits);
        }

        private string ReadString(int index) =>
            index >= 0 && index < _block.InternStrings.Count
                ? _block.InternStrings[index]
                : $"string[{index}]";

        private string ReadField(int index, bool staticField)
        {
            if (index < 0 || index >= _block.Fields.Count)
            {
                return $"field[{index}]";
            }

            IFixFieldInfo field = _block.Fields[index];
            return staticField
                ? $"{field.DeclaringType}.{CleanFieldName(field.Name)}"
                : CleanFieldName(field.Name);
        }

        private string ReadFieldName(int index) =>
            index >= 0 && index < _block.Fields.Count
                ? CleanFieldName(_block.Fields[index].Name)
                : $"field[{index}]";

        private string ReadType(int index) =>
            index >= 0 && index < _block.ExternTypes.Count
                ? _block.ExternTypes[index]
                : $"type[{index}]";

        private static string Quote(string value) =>
            "\"" + value
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal)
                .Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal) + "\"";

        private static string CleanFieldName(string name)
        {
            const string suffix = ">k__BackingField";
            return name.StartsWith("<", StringComparison.Ordinal) &&
                   name.EndsWith(suffix, StringComparison.Ordinal)
                ? name[1..^suffix.Length]
                : name;
        }
    }

    private sealed class Value
    {
        public Value(string text, bool isCall = false)
        {
            Text = text;
            IsCall = isCall;
        }

        public string Text { get; }
        public bool IsCall { get; }
    }
}
