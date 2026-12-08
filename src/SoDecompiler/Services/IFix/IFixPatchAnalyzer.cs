using System.IO;
using System.Reflection;
using System.Text;
using SoDecompiler.Models;

namespace SoDecompiler.Services;

public static class IFixPatchAnalyzer
{
    private const string PatchMagic = "IFIXPKG1";

    public static bool HasIFixMagic(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[8];
            return stream.Read(header) == header.Length &&
                   header.SequenceEqual("IFIXPKG1"u8);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<IFixPatchResult> AnalyzeAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        byte[] data = await File.ReadAllBytesAsync(path, cancellationToken);
        return await Task.Run(() => Analyze(data, path), cancellationToken);
    }

    public static IFixPatchResult Analyze(byte[] data, string path)
    {
        if (data.Length < 12 ||
            !data.AsSpan(0, 8).SequenceEqual(Encoding.ASCII.GetBytes(PatchMagic)))
        {
            throw new InvalidDataException("不是有效的 IFIXPKG1 补丁文件。");
        }

        int version = BitConverter.ToInt32(data, 8);
        int offset = 12;
        var blocks = new List<IFixPatchBlock>();
        while (offset < data.Length)
        {
            if (offset + 12 > data.Length)
            {
                throw new InvalidDataException("补丁块头不完整。");
            }

            int blockSize = BitConverter.ToInt32(data, offset);
            if (blockSize < 8 || offset + 4L + blockSize > data.Length)
            {
                throw new InvalidDataException($"补丁块长度无效：{blockSize}。");
            }

            ulong instructionMagic = BitConverter.ToUInt64(data, offset + 4);
            int bodyStart = offset + 12;
            int bodyLength = blockSize - 8;
            IFixOpcodeProfile? profile = IFixOpcodeProfile.Find(instructionMagic);

            using var bodyStream = new MemoryStream(data, bodyStart, bodyLength, writable: false);
            using var reader = new BinaryReader(bodyStream, Encoding.UTF8, leaveOpen: true);
            blocks.Add(ParseBlock(reader, bodyStream, instructionMagic, profile));
            if (bodyStream.Position != bodyStream.Length)
            {
                throw new InvalidDataException(
                    $"补丁块解析未结束：{bodyStream.Position}/{bodyStream.Length}。");
            }

            offset += 4 + blockSize;
        }

        var methods = BuildMethodViews(blocks);
        return new IFixPatchResult
        {
            FilePath = path,
            FileName = Path.GetFileName(path),
            FileSize = data.LongLength,
            Version = version,
            Blocks = blocks,
            Methods = methods
        };
    }

    private static IFixPatchBlock ParseBlock(
        BinaryReader reader,
        Stream stream,
        ulong magic,
        IFixOpcodeProfile? profile)
    {
        string bridge = reader.ReadString();
        int typeCount = ReadCount(reader, "外部类型");
        var externTypes = new List<string>(typeCount);
        for (int index = 0; index < typeCount; index++)
        {
            externTypes.Add(IFixTypeFormatter.Shorten(reader.ReadString()));
        }

        int methodCount = ReadCount(reader, "方法体");
        var methods = new List<IFixMethodBody>(methodCount);
        for (int index = 0; index < methodCount; index++)
        {
            int codeSize = ReadCount(reader, "指令");
            var instructions = new List<IFixInstruction>(codeSize);
            for (int codeIndex = 0; codeIndex < codeSize; codeIndex++)
            {
                instructions.Add(new IFixInstruction(reader.ReadInt32(), reader.ReadInt32()));
            }

            int handlerCount = ReadCount(reader, "异常处理");
            var handlers = new List<IFixExceptionHandler>(handlerCount);
            for (int handlerIndex = 0; handlerIndex < handlerCount; handlerIndex++)
            {
                handlers.Add(new IFixExceptionHandler(
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32()));
            }

            int localsCount = 0;
            int maxStack = 0;
            if (instructions.Count > 0 &&
                profile?.GetCodeName(instructions[0].Code) == "StackSpace")
            {
                localsCount = instructions[0].Operand >> 16;
                maxStack = instructions[0].Operand & 0xFFFF;
            }

            methods.Add(new IFixMethodBody
            {
                Index = index,
                LocalsCount = localsCount,
                MaxStack = maxStack,
                Instructions = instructions,
                ExceptionHandlers = handlers
            });
        }

        int externMethodCount = ReadCount(reader, "外部方法");
        var externMethods = new List<IFixMethodSignature>(externMethodCount);
        for (int index = 0; index < externMethodCount; index++)
        {
            long position = stream.Position;
            try
            {
                externMethods.Add(ReadMethod(reader, externTypes));
            }
            catch (Exception exception)
            {
                throw new InvalidDataException(
                    $"读取外部方法 #{index} 失败（偏移 0x{position:X}）：{exception.Message}",
                    exception);
            }
        }

        int stringCount = ReadCount(reader, "字符串");
        var internStrings = new List<string>(stringCount);
        for (int index = 0; index < stringCount; index++)
        {
            internStrings.Add(reader.ReadString());
        }

        int fieldCount = ReadCount(reader, "字段");
        var fields = new List<IFixFieldInfo>(fieldCount);
        for (int index = 0; index < fieldCount; index++)
        {
            bool isNew = reader.ReadBoolean();
            int declaringTypeId = reader.ReadInt32();
            string fieldName = reader.ReadString();
            string? fieldType = null;
            int fieldMethodId = -1;
            if (isNew)
            {
                fieldType = ReadType(externTypes, reader.ReadInt32());
                fieldMethodId = reader.ReadInt32();
            }

            fields.Add(new IFixFieldInfo
            {
                IsNew = isNew,
                DeclaringType = ReadType(externTypes, declaringTypeId),
                Name = fieldName,
                FieldType = fieldType,
                MethodId = fieldMethodId
            });
        }

        int staticFieldCount = ReadCount(reader, "静态字段");
        for (int index = 0; index < staticFieldCount; index++)
        {
            reader.ReadInt32();
            reader.ReadInt32();
        }

        int anonymousStoreyCount = ReadCount(reader, "匿名类型");
        if (anonymousStoreyCount > 0)
        {
            throw new NotSupportedException("补丁包含匿名类型存储，当前版本暂不支持。");
        }

        string wrappersManager = reader.ReadString();
        string assemblyName = reader.ReadString();
        int fixCount = ReadCount(reader, "热更方法");
        var fixes = new List<IFixFixInfo>(fixCount);
        for (int index = 0; index < fixCount; index++)
        {
            long position = stream.Position;
            try
            {
                IFixMethodSignature signature = ReadMethod(reader, externTypes);
                fixes.Add(new IFixFixInfo
                {
                    Method = signature,
                    MethodId = reader.ReadInt32()
                });
            }
            catch (Exception exception)
            {
                throw new InvalidDataException(
                    $"读取热更方法 #{index} 失败（偏移 0x{position:X}）：{exception.Message}",
                    exception);
            }
        }

        int newClassCount = ReadCount(reader, "新增类");
        var newClasses = new List<string>(newClassCount);
        for (int index = 0; index < newClassCount; index++)
        {
            newClasses.Add(reader.ReadString());
        }

        return new IFixPatchBlock
        {
            Magic = magic,
            ProfileName = profile?.Name ?? "未识别",
            AssemblyName = ShortAssemblyName(assemblyName),
            InterfaceBridge = IFixTypeFormatter.Shorten(bridge),
            WrappersManager = IFixTypeFormatter.Shorten(wrappersManager),
            ExternTypes = externTypes,
            Methods = methods,
            ExternMethods = externMethods,
            InternStrings = internStrings,
            Fields = fields,
            Fixes = fixes,
            NewClasses = newClasses
        };
    }

    private static IFixMethodSignature ReadMethod(
        BinaryReader reader,
        List<string> externTypes)
    {
        bool isGenericInstance = reader.ReadBoolean();
        int declaringTypeId = reader.ReadInt32();
        string name = reader.ReadString();
        int genericArgumentCount = 0;
        if (isGenericInstance)
        {
            genericArgumentCount = ReadCount(reader, "泛型参数");
            for (int index = 0; index < genericArgumentCount; index++)
            {
                reader.ReadInt32();
            }
        }

        int parameterCount = ReadCount(reader, "方法参数");
        var parameterTypes = new List<string>(parameterCount);
        for (int index = 0; index < parameterCount; index++)
        {
            parameterTypes.Add(isGenericInstance && reader.ReadBoolean()
                ? reader.ReadString()
                : ReadType(externTypes, reader.ReadInt32()));
        }

        return new IFixMethodSignature
        {
            IsGenericInstance = isGenericInstance,
            GenericArgumentCount = genericArgumentCount,
            DeclaringType = ReadType(externTypes, declaringTypeId),
            Name = name,
            ParameterTypes = parameterTypes
        };
    }

    private static List<IFixMethodView> BuildMethodViews(List<IFixPatchBlock> blocks)
    {
        var views = new List<IFixMethodView>();
        foreach (IFixPatchBlock block in blocks)
        {
            IFixOpcodeProfile? profile = IFixOpcodeProfile.Find(block.Magic);
            var fixedBodyIds = new HashSet<int>();
            foreach (IFixFixInfo fix in block.Fixes)
            {
                if (fix.MethodId < 0 || fix.MethodId >= block.Methods.Count)
                {
                    views.Add(new IFixMethodView
                    {
                        Title = fix.Method.DisplayName,
                        Subtitle = $"{block.AssemblyName} · 方法体 #{fix.MethodId} 不存在",
                        Disassembly = $"// 方法体 #{fix.MethodId} 不存在。"
                    });
                    continue;
                }

                fixedBodyIds.Add(fix.MethodId);
                IFixMethodBody body = block.Methods[fix.MethodId];
                views.Add(new IFixMethodView
                {
                    IsFixed = true,
                    Title = fix.Method.DisplayName,
                    Subtitle =
                        $"{block.AssemblyName} · 方法体 #{fix.MethodId} · " +
                        $"{body.Instructions.Count} 条指令",
                    Disassembly = IFixDisassembler.Disassemble(block, body, fix.Method, profile),
                    PseudoCode = IFixPseudoDecompiler.Generate(block, body, fix.Method, profile)
                });
            }

            for (int index = 0; index < block.Methods.Count; index++)
            {
                if (fixedBodyIds.Contains(index))
                {
                    continue;
                }

                IFixMethodBody body = block.Methods[index];
                string inferredName = IFixDisassembler.InferBodyName(block, body);
                views.Add(new IFixMethodView
                {
                    IsFixed = false,
                    Title = inferredName,
                    Subtitle = $"{block.AssemblyName} · 附加方法体 #{index} · {body.Instructions.Count} 条指令",
                    Disassembly = IFixDisassembler.Disassemble(block, body, null, profile),
                    PseudoCode = IFixPseudoDecompiler.Generate(block, body, null, profile)
                });
            }
        }

        return views;
    }

    private static string ReadType(List<string> types, int index) =>
        index >= 0 && index < types.Count ? types[index] : $"type[{index}]";

    private static int ReadCount(BinaryReader reader, string label)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > 1_000_000)
        {
            throw new InvalidDataException($"{label}数量无效：{count}。");
        }

        return count;
    }

    private static string ShortAssemblyName(string assemblyName)
    {
        string value = assemblyName.Trim().TrimStart(',').Trim();
        if (value.Length == 0)
        {
            return "未知程序集";
        }

        try
        {
            return new AssemblyName(value).Name ?? value;
        }
        catch
        {
            int comma = value.IndexOf(',');
            return comma > 0 ? value[..comma] : value;
        }
    }
}
