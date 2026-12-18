using System.Text;
using SoDecompiler.Models;

namespace SoDecompiler.Services;

public static class CodeOutlineParser
{
    private enum TokenKind
    {
        Word,
        Number,
        Literal,
        Punctuation
    }

    private readonly record struct Token(string Text, int Line, int Column, TokenKind Kind)
    {
        public bool IsWord => Kind == TokenKind.Word;
    }

    private enum ScopeKind
    {
        Root,
        Namespace,
        Type,
        Enum
    }

    private enum DelimiterKind
    {
        None,
        Block,
        Semicolon,
        Arrow,
        Assignment
    }

    private readonly record struct HeaderScan(int Start, int End, int DelimiterIndex, DelimiterKind Delimiter);
    private readonly record struct FieldCandidate(string Name, int Line, int Column);

    private sealed class DeclarationDraft
    {
        public CodeNodeKind Kind { get; init; }
        public string KindText { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string Signature { get; init; } = string.Empty;
        public int StartLine { get; init; }
        public int StartColumn { get; init; } = 1;
        public bool IsContainer { get; init; }
        public ScopeKind ChildScope { get; init; }
        public string? EnclosingTypeName { get; init; }
        public bool IsFileScopedNamespace { get; init; }
        public bool IsCStyleTypeDefinition { get; init; }
        public bool Skip { get; init; }
        public List<FieldCandidate>? Fields { get; init; }
    }

    private static readonly string[] MultiCharOperators =
    [
        "??=", ">>>=", "<<=", "=>", "::", "==", "!=", "<=", ">=", "&&", "||",
        "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "??", "?.", "->", "<<"
    ];

    private static readonly HashSet<string> CSharpReserved = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
        "void", "volatile", "while"
    };

    private static readonly HashSet<string> CReserved = new(StringComparer.Ordinal)
    {
        "auto", "break", "case", "char", "const", "continue", "default", "do", "double", "else",
        "enum", "extern", "float", "for", "goto", "if", "inline", "int", "long", "register",
        "restrict", "return", "short", "signed", "sizeof", "static", "struct", "switch", "typedef",
        "union", "unsigned", "void", "volatile", "while", "_Bool", "bool", "true", "false",
        "_Atomic", "_Complex", "_Generic", "_Imaginary", "_Noreturn", "_Static_assert",
        "_Thread_local", "thread_local", "nullptr", "class", "namespace", "template", "typename",
        "public", "private", "protected", "virtual", "override", "final", "new", "delete",
        "this", "operator", "friend", "explicit", "mutable", "constexpr", "noexcept", "using",
        "try", "catch", "throw", "alignas", "alignof", "decltype", "static_assert", "char8_t",
        "char16_t", "char32_t", "wchar_t", "consteval", "constinit", "co_await", "co_return",
        "co_yield", "concept", "requires"
    };

    private static readonly HashSet<string> CSharpTypeKeywords = new(StringComparer.Ordinal)
    {
        "class", "struct", "interface", "enum"
    };

    private static readonly HashSet<string> CTypeKeywords = new(StringComparer.Ordinal)
    {
        "struct", "union", "enum", "class"
    };

    private static readonly HashSet<string> KeywordsBeforeParenthesis = new(StringComparer.Ordinal)
    {
        "public", "private", "protected", "internal", "static", "readonly", "const", "volatile",
        "abstract", "virtual", "override", "sealed", "async", "unsafe", "extern", "partial",
        "required", "file", "ref", "scoped", "where", "operator", "return"
    };

    public static List<CodeTreeNode> Parse(string code, bool isCSharp)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return [];
        }

        List<Token> tokens = Tokenize(code);
        if (tokens.Count == 0)
        {
            return [];
        }

        return new OutlineParser(tokens, isCSharp).Parse();
    }

    private sealed class OutlineParser
    {
        private readonly List<Token> _tokens;
        private readonly bool _isCSharp;
        private readonly HashSet<string> _reservedWords;

        public OutlineParser(List<Token> tokens, bool isCSharp)
        {
            _tokens = tokens;
            _isCSharp = isCSharp;
            _reservedWords = isCSharp ? CSharpReserved : CReserved;
        }

        public List<CodeTreeNode> Parse()
        {
            var roots = new List<CodeTreeNode>();
            ParseScope(0, _tokens.Count, ScopeKind.Root, null, roots);
            return roots;
        }

        private void ParseScope(
            int start,
            int end,
            ScopeKind scope,
            string? enclosingType,
            ICollection<CodeTreeNode> target)
        {
            if (scope == ScopeKind.Enum)
            {
                ParseEnumMembers(start, end, target);
                return;
            }

            int index = start;
            while (index < end)
            {
                while (index < end && (_tokens[index].Text == ";" || _tokens[index].Text == "}"))
                {
                    index++;
                }

                if (index >= end)
                {
                    break;
                }

                int statementStart = index;
                int cursor = index;
                while (cursor < end && _tokens[cursor].Text == "[")
                {
                    int closeAttribute = FindMatching(cursor, "[", "]", end);
                    if (closeAttribute < 0)
                    {
                        break;
                    }

                    cursor = closeAttribute + 1;
                }

                index = cursor;
                if (index >= end)
                {
                    break;
                }

                if (_tokens[index].Text == ";" || _tokens[index].Text == "}")
                {
                    index++;
                    continue;
                }

                int headerStart = index;
                HeaderScan scan = ScanHeader(headerStart, end);
                if (scan.Delimiter == DelimiterKind.None)
                {
                    index = Math.Max(headerStart + 1, scan.DelimiterIndex);
                    continue;
                }

                if (scan.Delimiter == DelimiterKind.Block)
                {
                    int blockClose = FindMatching(scan.DelimiterIndex, "{", "}", end);
                    if (blockClose < 0)
                    {
                        break;
                    }

                    DeclarationDraft? draft = ClassifyHeader(
                        headerStart,
                        scan.End,
                        scan.Delimiter,
                        scope,
                        enclosingType,
                        blockClose,
                        end);

                    if (draft is not null && !draft.Skip)
                    {
                        int endLine = _tokens[blockClose].Line;
                        int nextIndex = blockClose + 1;
                        if (draft.IsContainer)
                        {
                            List<CodeTreeNode> nodes = CreateNodes(draft, endLine);
                            AddRange(target, nodes);
                            CodeTreeNode container = nodes[0];
                            ParseScope(
                                scan.DelimiterIndex + 1,
                                blockClose,
                                draft.ChildScope,
                                draft.EnclosingTypeName,
                                container.Children);
                            nextIndex = AdvanceAfterTypeBlock(blockClose, end, draft);
                        }
                        else if (draft.Kind is CodeNodeKind.Property or CodeNodeKind.Indexer or CodeNodeKind.Event)
                        {
                            if (nextIndex < end && _tokens[nextIndex].Text == "=")
                            {
                                int statementEnd = FindStatementEnd(nextIndex + 1, end);
                                int endToken = statementEnd >= 0 ? statementEnd : end - 1;
                                endLine = _tokens[Math.Clamp(endToken, headerStart, end - 1)].Line;
                                nextIndex = statementEnd >= 0 ? statementEnd + 1 : end;
                            }

                            AddRange(target, CreateNodes(draft, endLine));
                        }
                        else
                        {
                            AddRange(target, CreateNodes(draft, endLine));
                        }

                        index = nextIndex;
                    }
                    else
                    {
                        if (scope == ScopeKind.Root && !_isCSharp && IsExternBlockHeader(headerStart, scan.End))
                        {
                            ParseScope(scan.DelimiterIndex + 1, blockClose, ScopeKind.Root, null, target);
                        }

                        index = blockClose + 1;
                    }
                }
                else if (scan.Delimiter == DelimiterKind.Semicolon)
                {
                    DeclarationDraft? draft = ClassifyHeader(
                        headerStart,
                        scan.End,
                        scan.Delimiter,
                        scope,
                        enclosingType,
                        -1,
                        end);

                    int nextIndex = scan.DelimiterIndex + 1;
                    if (draft is not null && !draft.Skip)
                    {
                        if (draft.IsFileScopedNamespace)
                        {
                            int endLine = _tokens[Math.Max(headerStart, end - 1)].Line;
                            List<CodeTreeNode> nodes = CreateNodes(draft, endLine);
                            AddRange(target, nodes);
                            ParseScope(nextIndex, end, ScopeKind.Namespace, null, nodes[0].Children);
                            break;
                        }

                        AddRange(target, CreateNodes(draft, _tokens[scan.DelimiterIndex].Line));
                    }

                    index = nextIndex;
                }
                else if (scan.Delimiter == DelimiterKind.Arrow)
                {
                    int statementEnd = FindStatementEnd(scan.DelimiterIndex + 1, end);
                    int endToken = statementEnd >= 0 ? statementEnd : end - 1;
                    DeclarationDraft? draft = ClassifyHeader(
                        headerStart,
                        scan.End,
                        scan.Delimiter,
                        scope,
                        enclosingType,
                        -1,
                        end);

                    if (draft is not null && !draft.Skip)
                    {
                        AddRange(target, CreateNodes(draft, _tokens[Math.Clamp(endToken, headerStart, end - 1)].Line));
                    }

                    index = statementEnd >= 0 ? statementEnd + 1 : end;
                }
                else if (scan.Delimiter == DelimiterKind.Assignment)
                {
                    int statementEnd = FindStatementEnd(scan.DelimiterIndex + 1, end);
                    int endToken = statementEnd >= 0 ? statementEnd : end - 1;
                    DeclarationDraft? draft = ClassifyHeader(
                        headerStart,
                        scan.End,
                        scan.Delimiter,
                        scope,
                        enclosingType,
                        -1,
                        end);

                    if (draft is not null && !draft.Skip)
                    {
                        AddRange(target, CreateNodes(draft, _tokens[Math.Clamp(endToken, headerStart, end - 1)].Line));
                    }

                    index = statementEnd >= 0 ? statementEnd + 1 : end;
                }

                if (index <= statementStart)
                {
                    index = statementStart + 1;
                }
            }
        }

        private HeaderScan ScanHeader(int start, int limit)
        {
            int parenDepth = 0;
            int bracketDepth = 0;
            for (int index = start; index < limit; index++)
            {
                string text = _tokens[index].Text;
                if (parenDepth == 0 && bracketDepth == 0)
                {
                    switch (text)
                    {
                        case "{":
                            return new HeaderScan(start, index, index, DelimiterKind.Block);
                        case "}":
                            return new HeaderScan(start, index, index, DelimiterKind.None);
                        case ";":
                            return new HeaderScan(start, index, index, DelimiterKind.Semicolon);
                        case "=>":
                            return new HeaderScan(start, index, index, DelimiterKind.Arrow);
                        case "=":
                            return new HeaderScan(start, index, index, DelimiterKind.Assignment);
                    }
                }

                if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
            }

            return new HeaderScan(start, limit, limit, DelimiterKind.None);
        }

        private DeclarationDraft? ClassifyHeader(
            int start,
            int end,
            DelimiterKind delimiter,
            ScopeKind scope,
            string? enclosingType,
            int blockClose,
            int blockLimit)
        {
            if (start >= end)
            {
                return null;
            }

            if (_isCSharp && _tokens[start].Text == "namespace")
            {
                return BuildNamespaceDraft(start, end, delimiter);
            }

            DeclarationDraft? typeDraft = TryBuildTypeDraft(start, end, delimiter, blockClose, blockLimit);
            if (typeDraft is not null)
            {
                return typeDraft;
            }

            if (!_isCSharp && _tokens[start].Text == "typedef")
            {
                return BuildTypeAliasDraft(start, end);
            }

            if (_isCSharp && IsCSharpDirectiveHeader(start, end))
            {
                return null;
            }

            if ((_isCSharp || scope != ScopeKind.Type) &&
                TryFindParameterGroup(start, end, out int parameterOpen, out int parameterClose))
            {
                int operatorIndex = FindOperatorKeyword(start, parameterOpen);
                if (operatorIndex >= 0)
                {
                    return BuildOperatorDraft(start, end, operatorIndex, parameterOpen);
                }

                if (TryGetMethodName(start, parameterOpen, out int nameStart, out int nameIndex, out bool isDestructor))
                {
                    return BuildMethodDraft(
                        start,
                        end,
                        delimiter,
                        enclosingType,
                        parameterOpen,
                        parameterClose,
                        nameStart,
                        nameIndex,
                        isDestructor);
                }
            }

            bool hasEvent = _isCSharp && ContainsTopLevelWord(start, end, "event");
            if (_isCSharp && delimiter is DelimiterKind.Block or DelimiterKind.Arrow)
            {
                return BuildPropertyOrEventDraft(start, end, hasEvent);
            }

            if (delimiter is not (DelimiterKind.Semicolon or DelimiterKind.Assignment))
            {
                return null;
            }

            if (_isCSharp)
            {
                if (hasEvent)
                {
                    List<FieldCandidate> eventFields = ExtractFieldNames(start, end);
                    if (eventFields.Count == 0)
                    {
                        return null;
                    }

                    return new DeclarationDraft
                    {
                        Kind = CodeNodeKind.Event,
                        KindText = "事件",
                        Signature = FormatSignature(start, end),
                        StartLine = _tokens[start].Line,
                        StartColumn = _tokens[start].Column,
                        Fields = eventFields
                    };
                }
            }
            else if (scope == ScopeKind.Root && _tokens[start].Text == "extern")
            {
                return null;
            }

            List<FieldCandidate> fields = ExtractFieldNames(start, end);
            if (fields.Count == 0)
            {
                return null;
            }

            bool isGlobal = !_isCSharp && scope == ScopeKind.Root;
            return new DeclarationDraft
            {
                Kind = isGlobal ? CodeNodeKind.GlobalVariable : CodeNodeKind.Field,
                KindText = isGlobal ? "变量" : "字段",
                Signature = FormatSignature(start, end),
                StartLine = fields[0].Line,
                StartColumn = fields[0].Column,
                Fields = fields
            };
        }

        private DeclarationDraft? TryBuildTypeDraft(
            int start,
            int end,
            DelimiterKind delimiter,
            int blockClose,
            int blockLimit)
        {
            int parenDepth = 0;
            int bracketDepth = 0;
            HashSet<string> typeKeywords = _isCSharp ? CSharpTypeKeywords : CTypeKeywords;

            for (int index = start; index < end; index++)
            {
                Token token = _tokens[index];
                string text = token.Text;
                if (parenDepth == 0 && bracketDepth == 0)
                {
                    if (text == "(" || (_isCSharp && text == "where"))
                    {
                        break;
                    }

                    if (_isCSharp && text == "delegate")
                    {
                        return BuildDelegateDraft(start, end);
                    }

                    if (_isCSharp &&
                        text == "record" &&
                        index + 1 < end &&
                        _tokens[index + 1].IsWord)
                    {
                        int nameIndex = index + 1;
                        if (_tokens[nameIndex].Text is "class" or "struct")
                        {
                            nameIndex++;
                        }

                        return BuildTypeDraft(
                            CodeNodeKind.Record,
                            "记录",
                            start,
                            end,
                            delimiter,
                            blockClose,
                            blockLimit,
                            nameIndex);
                    }

                    if (token.IsWord && typeKeywords.Contains(text))
                    {
                        CodeNodeKind kind = text switch
                        {
                            "struct" => CodeNodeKind.Struct,
                            "union" => CodeNodeKind.Union,
                            "interface" => CodeNodeKind.Interface,
                            "enum" => CodeNodeKind.Enum,
                            _ => CodeNodeKind.Class
                        };
                        string kindText = kind switch
                        {
                            CodeNodeKind.Struct => "结构体",
                            CodeNodeKind.Union => "联合体",
                            CodeNodeKind.Interface => "接口",
                            CodeNodeKind.Enum => "枚举",
                            _ => "类"
                        };
                        return BuildTypeDraft(
                            kind,
                            kindText,
                            start,
                            end,
                            delimiter,
                            blockClose,
                            blockLimit,
                            index + 1);
                    }
                }

                if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
            }

            return null;
        }

        private DeclarationDraft BuildTypeDraft(
            CodeNodeKind kind,
            string kindText,
            int start,
            int end,
            DelimiterKind delimiter,
            int blockClose,
            int blockLimit,
            int nameIndex)
        {
            if (!TryReadTypeName(nameIndex, end, out string name, out _))
            {
                string? alias = blockClose >= 0 ? FindAliasAfterBlock(blockClose, blockLimit) : null;
                name = alias ?? kind switch
                {
                    CodeNodeKind.Enum => "匿名枚举",
                    CodeNodeKind.Union => "匿名联合体",
                    _ => "匿名结构体"
                };
            }

            bool isContainer = delimiter == DelimiterKind.Block;
            bool isCStyleType = !_isCSharp &&
                isContainer &&
                kind is CodeNodeKind.Struct or CodeNodeKind.Union or CodeNodeKind.Enum or CodeNodeKind.Class;

            return new DeclarationDraft
            {
                Kind = kind,
                KindText = kindText,
                DisplayName = name,
                Signature = FormatSignature(start, end),
                StartLine = _tokens[start].Line,
                StartColumn = _tokens[start].Column,
                IsContainer = isContainer,
                ChildScope = kind == CodeNodeKind.Enum ? ScopeKind.Enum : ScopeKind.Type,
                EnclosingTypeName = isContainer ? name.TrimStart('@') : null,
                IsCStyleTypeDefinition = isCStyleType
            };
        }

        private DeclarationDraft? BuildDelegateDraft(int start, int end)
        {
            string displayName;
            if (TryFindParameterGroup(start, end, out int parameterOpen, out int parameterClose) &&
                TryGetMethodName(start, parameterOpen, out int nameStart, out _, out _))
            {
                string parameters = CompactText(FormatTokens(_tokens, parameterOpen + 1, parameterClose), 46);
                displayName = $"{FormatTokens(_tokens, nameStart, parameterOpen)}({parameters})";
            }
            else
            {
                int nameIndex = -1;
                for (int index = start + 1; index < end; index++)
                {
                    if (IsNameToken(_tokens[index]))
                    {
                        nameIndex = index;
                    }
                }

                if (nameIndex < 0)
                {
                    return null;
                }

                displayName = _tokens[nameIndex].Text;
            }

            return new DeclarationDraft
            {
                Kind = CodeNodeKind.Delegate,
                KindText = "委托",
                DisplayName = displayName,
                Signature = FormatSignature(start, end),
                StartLine = _tokens[start].Line,
                StartColumn = _tokens[start].Column
            };
        }

        private DeclarationDraft? BuildTypeAliasDraft(int start, int end)
        {
            int nameIndex = -1;
            for (int index = start + 1; index < end; index++)
            {
                if (_tokens[index].Text == "(" &&
                    index + 3 < end &&
                    _tokens[index + 1].Text == "*" &&
                    IsNameToken(_tokens[index + 2]) &&
                    _tokens[index + 3].Text == ")")
                {
                    nameIndex = index + 2;
                    break;
                }
            }

            if (nameIndex < 0)
            {
                int parenDepth = 0;
                for (int index = start + 1; index < end; index++)
                {
                    string text = _tokens[index].Text;
                    if (text == "(")
                    {
                        parenDepth++;
                    }
                    else if (text == ")")
                    {
                        parenDepth = Math.Max(0, parenDepth - 1);
                    }
                    else if (parenDepth == 0 && IsNameToken(_tokens[index]))
                    {
                        nameIndex = index;
                    }
                }
            }

            if (nameIndex < 0)
            {
                return null;
            }

            return new DeclarationDraft
            {
                Kind = CodeNodeKind.TypeAlias,
                KindText = "类型别名",
                DisplayName = _tokens[nameIndex].Text,
                Signature = FormatSignature(start, end),
                StartLine = _tokens[start].Line,
                StartColumn = _tokens[start].Column
            };
        }

        private DeclarationDraft BuildNamespaceDraft(int start, int end, DelimiterKind delimiter)
        {
            var builder = new StringBuilder();
            for (int index = start + 1; index < end; index++)
            {
                Token token = _tokens[index];
                if (token.Text == "where")
                {
                    break;
                }

                if (token.IsWord || token.Text is "." or "::")
                {
                    builder.Append(token.Text);
                }
            }

            string name = builder.Length > 0 ? builder.ToString() : "全局命名空间";
            return new DeclarationDraft
            {
                Kind = CodeNodeKind.Namespace,
                KindText = "命名空间",
                DisplayName = name,
                Signature = FormatSignature(start, end),
                StartLine = _tokens[start].Line,
                StartColumn = _tokens[start].Column,
                IsContainer = true,
                ChildScope = ScopeKind.Namespace,
                IsFileScopedNamespace = delimiter == DelimiterKind.Semicolon
            };
        }

        private DeclarationDraft? BuildOperatorDraft(int start, int end, int operatorIndex, int parameterOpen)
        {
            string operatorPart = FormatTokens(_tokens, operatorIndex + 1, parameterOpen);
            bool isConversion = operatorIndex > start &&
                _tokens[operatorIndex - 1].Text is "implicit" or "explicit";
            string displayName = isConversion
                ? $"{_tokens[operatorIndex - 1].Text} operator {operatorPart}"
                : $"operator {operatorPart}";

            return new DeclarationDraft
            {
                Kind = CodeNodeKind.Operator,
                KindText = "运算符",
                DisplayName = displayName,
                Signature = FormatSignature(start, end),
                StartLine = _tokens[start].Line,
                StartColumn = _tokens[start].Column
            };
        }

        private DeclarationDraft? BuildMethodDraft(
            int start,
            int end,
            DelimiterKind delimiter,
            string? enclosingType,
            int parameterOpen,
            int parameterClose,
            int nameStart,
            int nameIndex,
            bool isDestructor)
        {
            string head = FormatTokens(_tokens, nameStart, parameterOpen);
            string parameters = CompactText(FormatTokens(_tokens, parameterOpen + 1, parameterClose), 46);
            string displayName = $"{head}({parameters})";

            CodeNodeKind kind;
            string kindText;
            string simpleName = _tokens[nameIndex].Text.TrimStart('@');
            if (isDestructor)
            {
                kind = CodeNodeKind.Destructor;
                kindText = "析构";
            }
            else if (enclosingType is not null &&
                     nameStart == nameIndex &&
                     string.Equals(simpleName, enclosingType, StringComparison.Ordinal))
            {
                kind = CodeNodeKind.Constructor;
                kindText = "构造";
            }
            else if (_isCSharp)
            {
                kind = CodeNodeKind.Method;
                kindText = "方法";
            }
            else
            {
                kind = CodeNodeKind.Function;
                kindText = "函数";
            }

            return new DeclarationDraft
            {
                Kind = kind,
                KindText = kindText,
                DisplayName = displayName,
                Signature = FormatSignature(start, end),
                StartLine = _tokens[start].Line,
                StartColumn = _tokens[start].Column,
                Skip = !_isCSharp && delimiter == DelimiterKind.Semicolon
            };
        }

        private DeclarationDraft? BuildPropertyOrEventDraft(int start, int end, bool hasEvent)
        {
            if (TryGetIndexerDisplay(start, end, out string indexerDisplay))
            {
                return new DeclarationDraft
                {
                    Kind = CodeNodeKind.Indexer,
                    KindText = "索引器",
                    DisplayName = indexerDisplay,
                    Signature = FormatSignature(start, end),
                    StartLine = _tokens[start].Line,
                    StartColumn = _tokens[start].Column
                };
            }

            string? name = TryExtractMemberName(start, end);
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            return new DeclarationDraft
            {
                Kind = hasEvent ? CodeNodeKind.Event : CodeNodeKind.Property,
                KindText = hasEvent ? "事件" : "属性",
                DisplayName = name!,
                Signature = FormatSignature(start, end),
                StartLine = _tokens[start].Line,
                StartColumn = _tokens[start].Column
            };
        }

        private bool TryFindParameterGroup(int start, int end, out int open, out int close)
        {
            var groups = new List<(int Open, int Close)>();
            for (int index = start; index < end; index++)
            {
                string text = _tokens[index].Text;
                if (_isCSharp && text == "where")
                {
                    break;
                }

                if (_isCSharp && text == ":" && groups.Count > 0)
                {
                    break;
                }

                if (text == "(")
                {
                    int match = FindMatching(index, "(", ")", end);
                    if (match < 0)
                    {
                        break;
                    }

                    groups.Add((index, match));
                    index = match;
                }
            }

            for (int groupIndex = groups.Count - 1; groupIndex >= 0; groupIndex--)
            {
                (int groupOpen, int groupClose) = groups[groupIndex];
                int before = groupOpen - 1;
                if (before < start)
                {
                    continue;
                }

                if (_tokens[before].Text is "base" or "this")
                {
                    continue;
                }

                open = groupOpen;
                close = groupClose;
                return true;
            }

            open = -1;
            close = -1;
            return false;
        }

        private bool TryGetMethodName(
            int start,
            int parameterOpen,
            out int nameStart,
            out int nameIndex,
            out bool isDestructor)
        {
            int before = parameterOpen - 1;
            if (before < start)
            {
                nameStart = nameIndex = -1;
                isDestructor = false;
                return false;
            }

            if (_tokens[before].Text == ">")
            {
                int angleOpen = FindMatchingAngleBackward(before, start);
                if (angleOpen <= start)
                {
                    nameStart = nameIndex = -1;
                    isDestructor = false;
                    return false;
                }

                before = angleOpen - 1;
            }

            if (before < start || !IsNameToken(_tokens[before]))
            {
                nameStart = nameIndex = -1;
                isDestructor = false;
                return false;
            }

            nameIndex = before;
            nameStart = FindQualifiedNameStart(nameIndex, start);
            isDestructor = nameStart == nameIndex &&
                nameIndex > start &&
                _tokens[nameIndex - 1].Text == "~";

            if (isDestructor)
            {
                nameStart = nameIndex - 1;
            }

            return true;
        }

        private int FindOperatorKeyword(int start, int end)
        {
            int parenDepth = 0;
            int bracketDepth = 0;
            for (int index = start; index < end; index++)
            {
                string text = _tokens[index].Text;
                if (parenDepth == 0 && bracketDepth == 0 && text == "operator")
                {
                    return index;
                }

                if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
            }

            return -1;
        }

        private int FindQualifiedNameStart(int nameIndex, int start)
        {
            int result = nameIndex;
            int cursor = nameIndex - 1;
            while (cursor >= start && _tokens[cursor].Text == ".")
            {
                int qualifierEnd = cursor - 1;
                if (qualifierEnd < start)
                {
                    break;
                }

                if (_tokens[qualifierEnd].Text == ">")
                {
                    int angleOpen = FindMatchingAngleBackward(qualifierEnd, start);
                    if (angleOpen <= start)
                    {
                        break;
                    }

                    qualifierEnd = angleOpen - 1;
                }

                if (qualifierEnd < start || !IsNameToken(_tokens[qualifierEnd]))
                {
                    break;
                }

                result = qualifierEnd;
                cursor = qualifierEnd - 1;
            }

            return result;
        }

        private string? TryExtractMemberName(int start, int end)
        {
            int nameIndex = -1;
            int parenDepth = 0;
            int bracketDepth = 0;
            int angleDepth = 0;
            for (int index = start; index < end; index++)
            {
                string text = _tokens[index].Text;
                if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
                else if (text == "<")
                {
                    angleDepth++;
                }
                else if (text == ">" && angleDepth > 0)
                {
                    angleDepth--;
                }
                else if (parenDepth == 0 && bracketDepth == 0 && angleDepth == 0 && IsNameToken(_tokens[index]))
                {
                    nameIndex = index;
                }
            }

            if (nameIndex < 0)
            {
                return null;
            }

            int nameStart = FindQualifiedNameStart(nameIndex, start);
            return FormatTokens(_tokens, nameStart, nameIndex + 1);
        }

        private bool TryGetIndexerDisplay(int start, int end, out string display)
        {
            int parenDepth = 0;
            int bracketDepth = 0;
            int angleDepth = 0;
            for (int index = start; index < end; index++)
            {
                string text = _tokens[index].Text;
                if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
                else if (text == "<")
                {
                    angleDepth++;
                }
                else if (text == ">" && angleDepth > 0)
                {
                    angleDepth--;
                }
                else if (text == "this" &&
                         parenDepth == 0 &&
                         bracketDepth == 0 &&
                         angleDepth == 0 &&
                         index + 1 < end &&
                         _tokens[index + 1].Text == "[")
                {
                    int close = FindMatching(index + 1, "[", "]", end);
                    if (close > index + 1)
                    {
                        string parameters = CompactText(FormatTokens(_tokens, index + 2, close), 46);
                        display = $"this[{parameters}]";
                        return true;
                    }
                }
            }

            display = string.Empty;
            return false;
        }

        private bool ContainsTopLevelWord(int start, int end, string word)
        {
            int parenDepth = 0;
            int bracketDepth = 0;
            int angleDepth = 0;
            for (int index = start; index < end; index++)
            {
                string text = _tokens[index].Text;
                if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
                else if (text == "<")
                {
                    angleDepth++;
                }
                else if (text == ">" && angleDepth > 0)
                {
                    angleDepth--;
                }
                else if (parenDepth == 0 && bracketDepth == 0 && angleDepth == 0 && text == word)
                {
                    return true;
                }
            }

            return false;
        }

        private List<FieldCandidate> ExtractFieldNames(int start, int end)
        {
            var fields = new List<FieldCandidate>();
            var segments = new List<(int Start, int End)>();
            int segmentStart = start;
            int parenDepth = 0;
            int bracketDepth = 0;
            int angleDepth = 0;

            for (int index = start; index < end; index++)
            {
                string text = _tokens[index].Text;
                if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
                else if (text == "<")
                {
                    angleDepth++;
                }
                else if (text == ">" && angleDepth > 0)
                {
                    angleDepth--;
                }
                else if (text == "," && parenDepth == 0 && bracketDepth == 0 && angleDepth == 0)
                {
                    segments.Add((segmentStart, index));
                    segmentStart = index + 1;
                }
            }

            segments.Add((segmentStart, end));
            for (int segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
            {
                (int segStart, int segEnd) = segments[segmentIndex];
                int stop = FindTopLevelColon(segStart, segEnd);
                int candidate = -1;
                parenDepth = 0;
                bracketDepth = 0;
                angleDepth = 0;

                for (int index = segStart; index < stop; index++)
                {
                    string text = _tokens[index].Text;
                    if (text == "(")
                    {
                        parenDepth++;
                    }
                    else if (text == ")")
                    {
                        parenDepth = Math.Max(0, parenDepth - 1);
                    }
                    else if (text == "[")
                    {
                        bracketDepth++;
                    }
                    else if (text == "]")
                    {
                        bracketDepth = Math.Max(0, bracketDepth - 1);
                    }
                    else if (text == "<")
                    {
                        angleDepth++;
                    }
                    else if (text == ">" && angleDepth > 0)
                    {
                        angleDepth--;
                    }
                    else if (parenDepth == 0 && bracketDepth == 0 && angleDepth == 0 && IsNameToken(_tokens[index]))
                    {
                        candidate = index;
                        if (segmentIndex > 0)
                        {
                            break;
                        }
                    }
                }

                if (candidate < 0)
                {
                    candidate = FindFunctionPointerName(segStart, stop);
                }

                if (candidate >= 0)
                {
                    fields.Add(new FieldCandidate(
                        _tokens[candidate].Text,
                        _tokens[candidate].Line,
                        _tokens[candidate].Column));
                }
            }

            return fields;
        }

        private int FindTopLevelColon(int start, int end)
        {
            int parenDepth = 0;
            int bracketDepth = 0;
            int angleDepth = 0;
            for (int index = start; index < end; index++)
            {
                string text = _tokens[index].Text;
                if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
                else if (text == "<")
                {
                    angleDepth++;
                }
                else if (text == ">" && angleDepth > 0)
                {
                    angleDepth--;
                }
                else if (text == ":" && parenDepth == 0 && bracketDepth == 0 && angleDepth == 0)
                {
                    return index;
                }
            }

            return end;
        }

        private int FindFunctionPointerName(int start, int end)
        {
            for (int index = start; index + 3 < end; index++)
            {
                if (_tokens[index].Text == "(" &&
                    _tokens[index + 1].Text == "*" &&
                    IsNameToken(_tokens[index + 2]) &&
                    _tokens[index + 3].Text == ")")
                {
                    return index + 2;
                }
            }

            return -1;
        }

        private void ParseEnumMembers(int start, int end, ICollection<CodeTreeNode> target)
        {
            int segmentStart = start;
            int parenDepth = 0;
            int bracketDepth = 0;
            int braceDepth = 0;

            for (int index = start; index <= end; index++)
            {
                bool atEnd = index == end;
                string text = atEnd ? "," : _tokens[index].Text;
                if (!atEnd)
                {
                    if (text == "(")
                    {
                        parenDepth++;
                    }
                    else if (text == ")")
                    {
                        parenDepth = Math.Max(0, parenDepth - 1);
                    }
                    else if (text == "[")
                    {
                        bracketDepth++;
                    }
                    else if (text == "]")
                    {
                        bracketDepth = Math.Max(0, bracketDepth - 1);
                    }
                    else if (text == "{")
                    {
                        braceDepth++;
                    }
                    else if (text == "}")
                    {
                        braceDepth = Math.Max(0, braceDepth - 1);
                    }
                }

                if (text == "," && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
                {
                    int segEnd = index;
                    int cursor = segmentStart;
                    while (cursor < segEnd && _tokens[cursor].Text == "[")
                    {
                        int closeAttribute = FindMatching(cursor, "[", "]", segEnd);
                        if (closeAttribute < 0)
                        {
                            break;
                        }

                        cursor = closeAttribute + 1;
                    }

                    int nameIndex = -1;
                    int innerParen = 0;
                    int innerBracket = 0;
                    for (int memberIndex = cursor; memberIndex < segEnd; memberIndex++)
                    {
                        string memberText = _tokens[memberIndex].Text;
                        if (memberText == "(")
                        {
                            innerParen++;
                        }
                        else if (memberText == ")")
                        {
                            innerParen = Math.Max(0, innerParen - 1);
                        }
                        else if (memberText == "[")
                        {
                            innerBracket++;
                        }
                        else if (memberText == "]")
                        {
                            innerBracket = Math.Max(0, innerBracket - 1);
                        }
                        else if (innerParen == 0 && innerBracket == 0 && IsNameToken(_tokens[memberIndex]))
                        {
                            nameIndex = memberIndex;
                            break;
                        }
                    }

                    if (nameIndex >= 0 && segEnd > segmentStart)
                    {
                        string signature = CompactText(FormatTokens(_tokens, cursor, segEnd), 180);
                        target.Add(new CodeTreeNode
                        {
                            Kind = CodeNodeKind.EnumMember,
                            KindText = "枚举值",
                            DisplayName = _tokens[nameIndex].Text,
                            Signature = signature,
                            StartLine = _tokens[nameIndex].Line,
                            StartColumn = _tokens[nameIndex].Column,
                            EndLine = _tokens[Math.Max(nameIndex, segEnd - 1)].Line
                        });
                    }

                    segmentStart = index + 1;
                }
            }
        }

        private int AdvanceAfterTypeBlock(int blockClose, int limit, DeclarationDraft draft)
        {
            int next = blockClose + 1;
            if (next < limit && _tokens[next].Text == ";")
            {
                return next + 1;
            }

            if (_isCSharp || !draft.IsCStyleTypeDefinition)
            {
                return next;
            }

            int cursor = next;
            while (cursor < limit)
            {
                string text = _tokens[cursor].Text;
                if (text == ";")
                {
                    return cursor + 1;
                }

                if (text is "{" or "}" or "(" or ")")
                {
                    return next;
                }

                cursor++;
            }

            return next;
        }

        private string? FindAliasAfterBlock(int blockClose, int limit)
        {
            for (int index = blockClose + 1; index < limit; index++)
            {
                string text = _tokens[index].Text;
                if (text == ";")
                {
                    break;
                }

                if (text is "{" or "}" or "(" or ")")
                {
                    return null;
                }

                if (IsNameToken(_tokens[index]))
                {
                    return _tokens[index].Text;
                }
            }

            return null;
        }

        private int FindStatementEnd(int start, int limit)
        {
            int braceDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            for (int index = start; index < limit; index++)
            {
                string text = _tokens[index].Text;
                if (text == "{")
                {
                    braceDepth++;
                }
                else if (text == "}")
                {
                    if (braceDepth == 0)
                    {
                        return index - 1;
                    }

                    braceDepth--;
                }
                else if (text == "(")
                {
                    parenDepth++;
                }
                else if (text == ")")
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (text == "[")
                {
                    bracketDepth++;
                }
                else if (text == "]")
                {
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                }
                else if (text == ";" && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    return index;
                }
            }

            return -1;
        }

        private int FindMatching(int openIndex, string open, string close, int limit)
        {
            int depth = 0;
            for (int index = openIndex; index < limit; index++)
            {
                if (_tokens[index].Text == open)
                {
                    depth++;
                }
                else if (_tokens[index].Text == close)
                {
                    depth--;
                    if (depth == 0)
                    {
                        return index;
                    }
                }
            }

            return -1;
        }

        private int FindMatchingAngleBackward(int closeIndex, int start)
        {
            int depth = 0;
            for (int index = closeIndex; index >= start; index--)
            {
                string text = _tokens[index].Text;
                if (text == ">")
                {
                    depth++;
                }
                else if (text == "<")
                {
                    depth--;
                    if (depth == 0)
                    {
                        return index;
                    }
                }
            }

            return -1;
        }

        private bool TryReadTypeName(int nameIndex, int end, out string name, out int nextIndex)
        {
            if (nameIndex < end && IsNameToken(_tokens[nameIndex]))
            {
                name = _tokens[nameIndex].Text;
                nextIndex = nameIndex + 1;
                return true;
            }

            if (nameIndex + 2 < end &&
                _tokens[nameIndex].Text == "<" &&
                _tokens[nameIndex + 1].Text == ">" &&
                IsNameToken(_tokens[nameIndex + 2]))
            {
                name = "<>" + _tokens[nameIndex + 2].Text;
                nextIndex = nameIndex + 3;
                return true;
            }

            if (nameIndex < end && _tokens[nameIndex].Text == "<")
            {
                int close = FindMatching(nameIndex, "<", ">", end);
                if (close > nameIndex)
                {
                    name = FormatTokens(_tokens, nameIndex, close + 1);
                    nextIndex = close + 1;
                    return true;
                }
            }

            name = string.Empty;
            nextIndex = nameIndex;
            return false;
        }

        private bool IsExternBlockHeader(int start, int end)
        {
            return start < end &&
                _tokens[start].Text == "extern" &&
                (start + 1 >= end || !_tokens[start + 1].IsWord);
        }

        private bool IsCSharpDirectiveHeader(int start, int end)
        {
            string first = _tokens[start].Text;
            if (first == "using")
            {
                return true;
            }

            if (first == "global" && start + 1 < end && _tokens[start + 1].Text == "using")
            {
                return true;
            }

            if (first == "extern" && start + 1 < end && _tokens[start + 1].Text == "alias")
            {
                return true;
            }

            return false;
        }

        private bool IsNameToken(Token token)
        {
            return token.IsWord && (token.Text.StartsWith('@') || !_reservedWords.Contains(token.Text));
        }

        private string FormatSignature(int start, int end)
        {
            return CompactText(FormatTokens(_tokens, start, end), 220);
        }

        private static List<CodeTreeNode> CreateNodes(DeclarationDraft draft, int endLine)
        {
            var nodes = new List<CodeTreeNode>();
            if (draft.Fields is { Count: > 0 } fields)
            {
                foreach (FieldCandidate field in fields)
                {
                    nodes.Add(new CodeTreeNode
                    {
                        Kind = draft.Kind,
                        KindText = draft.KindText,
                        DisplayName = field.Name,
                        Signature = draft.Signature,
                        StartLine = field.Line,
                        StartColumn = field.Column,
                        EndLine = endLine
                    });
                }

                return nodes;
            }

            nodes.Add(new CodeTreeNode
            {
                Kind = draft.Kind,
                KindText = draft.KindText,
                DisplayName = draft.DisplayName,
                Signature = draft.Signature,
                StartLine = draft.StartLine,
                StartColumn = draft.StartColumn,
                EndLine = endLine
            });
            return nodes;
        }

        private static void AddRange(ICollection<CodeTreeNode> target, IEnumerable<CodeTreeNode> nodes)
        {
            foreach (CodeTreeNode node in nodes)
            {
                target.Add(node);
            }
        }
    }

    private static bool TryMatchStringStart(
        string code,
        int index,
        out int quoteIndex,
        out bool verbatim,
        out bool interpolated)
    {
        int length = code.Length;
        char current = code[index];
        if (current == '"')
        {
            quoteIndex = index;
            verbatim = false;
            interpolated = false;
            return true;
        }

        if (current == '@')
        {
            if (index + 1 < length && code[index + 1] == '"')
            {
                quoteIndex = index + 1;
                verbatim = true;
                interpolated = false;
                return true;
            }

            if (index + 2 < length && code[index + 1] == '$' && code[index + 2] == '"')
            {
                quoteIndex = index + 2;
                verbatim = true;
                interpolated = true;
                return true;
            }
        }

        if (current == '$')
        {
            int cursor = index;
            while (cursor < length && code[cursor] == '$')
            {
                cursor++;
            }

            if (cursor < length && code[cursor] == '@' && cursor + 1 < length && code[cursor + 1] == '"')
            {
                quoteIndex = cursor + 1;
                verbatim = true;
                interpolated = true;
                return true;
            }

            if (cursor < length && code[cursor] == '"')
            {
                quoteIndex = cursor;
                verbatim = false;
                interpolated = true;
                return true;
            }
        }

        quoteIndex = -1;
        verbatim = false;
        interpolated = false;
        return false;
    }

    private static List<Token> Tokenize(string code)
    {
        var tokens = new List<Token>();
        int index = 0;
        int line = 1;
        int lineStart = 0;
        bool atLineStart = true;
        int length = code.Length;

        while (index < length)
        {
            char current = code[index];
            if (current == '\uFEFF')
            {
                index++;
                continue;
            }

            if (current == '\r' || current == '\n')
            {
                AdvanceNewLine(code, ref index, ref line, ref lineStart);
                atLineStart = true;
                continue;
            }

            if (char.IsWhiteSpace(current))
            {
                index++;
                continue;
            }

            if (atLineStart && current == '#')
            {
                SkipPreprocessorLine(code, ref index, ref line, ref lineStart);
                atLineStart = true;
                continue;
            }

            atLineStart = false;

            if (current == '/' && index + 1 < length)
            {
                if (code[index + 1] == '/')
                {
                    index += 2;
                    while (index < length && code[index] != '\r' && code[index] != '\n')
                    {
                        index++;
                    }

                    continue;
                }

                if (code[index + 1] == '*')
                {
                    index += 2;
                    while (index < length)
                    {
                        if (code[index] == '*' && index + 1 < length && code[index + 1] == '/')
                        {
                            index += 2;
                            break;
                        }

                        if (code[index] == '\r' || code[index] == '\n')
                        {
                            AdvanceNewLine(code, ref index, ref line, ref lineStart);
                        }
                        else
                        {
                            index++;
                        }
                    }

                    continue;
                }
            }

            if (TryMatchStringStart(code, index, out int quoteIndex, out bool verbatim, out bool interpolated))
            {
                int literalStart = index;
                int literalLine = line;
                int literalColumn = index - lineStart + 1;
                ConsumeString(code, ref index, ref line, ref lineStart, quoteIndex, verbatim, interpolated);
                ReadOnlySpan<char> literalSpan = code.AsSpan(literalStart, index - literalStart);
                string literalText = literalSpan.Length <= 40 &&
                    literalSpan.IndexOfAny('\r', '\n') < 0
                    ? literalSpan.ToString()
                    : "\"…\"";
                tokens.Add(new Token(literalText, literalLine, literalColumn, TokenKind.Literal));
                continue;
            }

            if (current == '\'')
            {
                int literalStart = index;
                int literalLine = line;
                int literalColumn = index - lineStart + 1;
                ConsumeCharLiteral(code, ref index, ref line, ref lineStart);
                ReadOnlySpan<char> literalSpan = code.AsSpan(literalStart, index - literalStart);
                string literalText = literalSpan.Length <= 16 &&
                    literalSpan.IndexOfAny('\r', '\n') < 0
                    ? literalSpan.ToString()
                    : "'…'";
                tokens.Add(new Token(literalText, literalLine, literalColumn, TokenKind.Literal));
                continue;
            }

            if (char.IsLetter(current) ||
                current == '_' ||
                (current == '@' && index + 1 < length && (char.IsLetter(code[index + 1]) || code[index + 1] == '_')))
            {
                int start = index;
                index++;
                while (index < length && (char.IsLetterOrDigit(code[index]) || code[index] == '_'))
                {
                    index++;
                }

                tokens.Add(new Token(
                    code[start..index],
                    line,
                    start - lineStart + 1,
                    TokenKind.Word));
                continue;
            }

            if (char.IsDigit(current))
            {
                int start = index;
                index++;
                while (index < length &&
                       (char.IsLetterOrDigit(code[index]) ||
                        code[index] == '_' ||
                        (code[index] == '.' && index + 1 < length && char.IsDigit(code[index + 1]))))
                {
                    index++;
                }

                tokens.Add(new Token(
                    code[start..index],
                    line,
                    start - lineStart + 1,
                    TokenKind.Number));
                continue;
            }

            int tokenStart = index;
            string? matchedOperator = null;
            foreach (string candidate in MultiCharOperators)
            {
                if (index + candidate.Length <= length &&
                    string.CompareOrdinal(code, index, candidate, 0, candidate.Length) == 0)
                {
                    matchedOperator = candidate;
                    break;
                }
            }

            if (matchedOperator is not null)
            {
                index += matchedOperator.Length;
                tokens.Add(new Token(matchedOperator, line, tokenStart - lineStart + 1, TokenKind.Punctuation));
            }
            else
            {
                index++;
                tokens.Add(new Token(current.ToString(), line, tokenStart - lineStart + 1, TokenKind.Punctuation));
            }
        }

        return tokens;
    }

    private static void SkipPreprocessorLine(string code, ref int index, ref int line, ref int lineStart)
    {
        while (index < code.Length)
        {
            int end = index;
            while (end < code.Length && code[end] != '\r' && code[end] != '\n')
            {
                end++;
            }

            bool continued = end > index && code[end - 1] == '\\';
            index = end;
            if (index < code.Length)
            {
                AdvanceNewLine(code, ref index, ref line, ref lineStart);
            }

            if (!continued || index >= code.Length)
            {
                break;
            }
        }
    }

    private static void ConsumeString(
        string code,
        ref int index,
        ref int line,
        ref int lineStart,
        int quoteIndex,
        bool verbatim,
        bool interpolated)
    {
        int length = code.Length;
        int quoteCount = 0;
        while (quoteIndex + quoteCount < length && code[quoteIndex + quoteCount] == '"')
        {
            quoteCount++;
        }

        if (!verbatim && quoteCount >= 3)
        {
            index = quoteIndex + quoteCount;
            while (index < length)
            {
                if (code[index] == '"')
                {
                    int run = 0;
                    while (index + run < length && code[index + run] == '"')
                    {
                        run++;
                    }

                    if (run >= quoteCount)
                    {
                        index += quoteCount;
                        return;
                    }

                    index += run;
                    continue;
                }

                if (code[index] == '\r' || code[index] == '\n')
                {
                    AdvanceNewLine(code, ref index, ref line, ref lineStart);
                }
                else
                {
                    index++;
                }
            }

            return;
        }

        index = quoteIndex + 1;
        while (index < length)
        {
            char current = code[index];
            if (interpolated && current == '{')
            {
                if (index + 1 < length && code[index + 1] == '{')
                {
                    index += 2;
                    continue;
                }

                index++;
                ConsumeInterpolation(code, ref index, ref line, ref lineStart);
                continue;
            }

            if (interpolated &&
                current == '}' &&
                index + 1 < length &&
                code[index + 1] == '}')
            {
                index += 2;
                continue;
            }

            if (verbatim)
            {
                if (current == '"')
                {
                    if (index + 1 < length && code[index + 1] == '"')
                    {
                        index += 2;
                        continue;
                    }

                    index++;
                    return;
                }

                if (current == '\r' || current == '\n')
                {
                    AdvanceNewLine(code, ref index, ref line, ref lineStart);
                }
                else
                {
                    index++;
                }

                continue;
            }

            if (current == '\\')
            {
                index += Math.Min(2, length - index);
                continue;
            }

            if (current == '"')
            {
                index++;
                return;
            }

            if (current == '\r' || current == '\n')
            {
                AdvanceNewLine(code, ref index, ref line, ref lineStart);
            }
            else
            {
                index++;
            }
        }
    }

    private static void ConsumeInterpolation(
        string code,
        ref int index,
        ref int line,
        ref int lineStart)
    {
        int depth = 1;
        int length = code.Length;
        while (index < length && depth > 0)
        {
            char current = code[index];
            if (current == '\'')
            {
                ConsumeCharLiteral(code, ref index, ref line, ref lineStart);
                continue;
            }

            if (TryMatchStringStart(code, index, out int quoteIndex, out bool verbatim, out bool interpolated))
            {
                ConsumeString(code, ref index, ref line, ref lineStart, quoteIndex, verbatim, interpolated);
                continue;
            }

            if (current == '/' && index + 1 < length && code[index + 1] == '/')
            {
                index += 2;
                while (index < length && code[index] != '\r' && code[index] != '\n')
                {
                    index++;
                }

                continue;
            }

            if (current == '/' && index + 1 < length && code[index + 1] == '*')
            {
                index += 2;
                while (index < length)
                {
                    if (code[index] == '*' && index + 1 < length && code[index + 1] == '/')
                    {
                        index += 2;
                        break;
                    }

                    if (code[index] == '\r' || code[index] == '\n')
                    {
                        AdvanceNewLine(code, ref index, ref line, ref lineStart);
                    }
                    else
                    {
                        index++;
                    }
                }

                continue;
            }

            if (current == '{')
            {
                depth++;
                index++;
                continue;
            }

            if (current == '}')
            {
                depth--;
                index++;
                continue;
            }

            if (current == '\r' || current == '\n')
            {
                AdvanceNewLine(code, ref index, ref line, ref lineStart);
            }
            else
            {
                index++;
            }
        }
    }

    private static void ConsumeCharLiteral(
        string code,
        ref int index,
        ref int line,
        ref int lineStart)
    {
        int length = code.Length;
        index++;
        while (index < length)
        {
            char current = code[index];
            if (current == '\\')
            {
                index += Math.Min(2, length - index);
                continue;
            }

            if (current == '\'')
            {
                index++;
                return;
            }

            if (current == '\r' || current == '\n')
            {
                AdvanceNewLine(code, ref index, ref line, ref lineStart);
                return;
            }

            index++;
        }
    }

    private static void AdvanceNewLine(string code, ref int index, ref int line, ref int lineStart)
    {
        if (code[index] == '\r' && index + 1 < code.Length && code[index + 1] == '\n')
        {
            index += 2;
        }
        else
        {
            index++;
        }

        line++;
        lineStart = index;
    }

    private static bool IsKeywordBeforeParenthesis(string text)
    {
        return KeywordsBeforeParenthesis.Contains(text);
    }

    private static string FormatTokens(IReadOnlyList<Token> tokens, int start, int end)
    {
        var builder = new StringBuilder();
        Token? previous = null;
        for (int index = start; index < end; index++)
        {
            Token token = tokens[index];
            string text = token.Text;
            if (previous is { } prev)
            {
                string prevText = prev.Text;
                bool addSpace = true;
                if (text is "," or ")" or "]" or ">" or ";" or "." or "::" or "?." or "->" or "?" or "!" or "++" or "--" or "[" or "*" or "&")
                {
                    addSpace = false;
                }
                else if (text == "<" && prevText != "operator")
                {
                    addSpace = false;
                }
                else if (text == "(" && !IsKeywordBeforeParenthesis(prevText))
                {
                    addSpace = false;
                }
                else if (prevText is "(" or "[" or "<" or "." or "::" or "?." or "->" or "~" or "++" or "--" or "!")
                {
                    addSpace = false;
                }

                if (addSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }
            }

            builder.Append(text);
            previous = token;
        }

        return builder.ToString();
    }

    private static string CompactText(string text, int maxLength)
    {
        text = text.Trim();
        if (text.Length <= maxLength)
        {
            return text;
        }

        return text[..(maxLength - 1)].TrimEnd() + "…";
    }
}
