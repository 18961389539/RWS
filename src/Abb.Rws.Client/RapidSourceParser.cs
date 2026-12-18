using System.Net;
using System.Text;

namespace Abb.Rws.Client;

/// <summary>RAPID 词法单元类型。</summary>
public enum RapidTokenKind
{
    Whitespace,
    NewLine,
    Comment,
    Keyword,
    Identifier,
    Number,
    String,
    Operator,
    Punctuation,
    Unknown
}

/// <summary>RAPID 词法单元（含行列号，可用于语法高亮）。</summary>
public sealed record RapidToken(RapidTokenKind Kind, string Text, int Line, int Column);

/// <summary>RAPID 变量/常量声明。</summary>
public sealed record RapidVariableDeclaration(
    string Name,
    string DataType,
    string Storage,
    string? Dimensions,
    int Line,
    string? InitialValue = null);

/// <summary>RAPID 例行程序类型。</summary>
public enum RapidRoutineKind
{
    Procedure,
    Function,
    Trap
}

/// <summary>RAPID 例行程序声明与调用关系。</summary>
public sealed record RapidRoutineDeclaration(
    string Name,
    RapidRoutineKind Kind,
    string? ReturnType,
    int StartLine,
    int EndLine,
    IReadOnlyList<RapidVariableDeclaration> LocalVariables,
    IReadOnlyList<string> CalledRoutines,
    IReadOnlyList<string> Parameters);

/// <summary>解析后的 RAPID 模块结构。</summary>
public sealed record RapidModuleSyntax(
    string Name,
    string? ModuleType,
    int StartLine,
    int EndLine,
    IReadOnlyList<RapidRoutineDeclaration> Routines,
    IReadOnlyList<RapidVariableDeclaration> Variables,
    IReadOnlyList<string> CalledRoutines,
    IReadOnlyList<RapidToken> Tokens);

/// <summary>RAPID 语法错误。</summary>
public sealed record RapidSyntaxError(int Line, int Column, string Message);

/// <summary>RAPID 轻量解析结果。</summary>
public sealed record RapidParseResult(RapidModuleSyntax? Module, IReadOnlyList<RapidSyntaxError> Errors)
{
    public bool Success => Errors.Count == 0 && Module is not null;
}

/// <summary>源码差异行类型。</summary>
public enum RapidDiffKind
{
    Unchanged,
    Added,
    Removed,
    Modified
}

/// <summary>源码差异行。</summary>
public sealed record RapidDiffLine(
    RapidDiffKind Kind,
    int? OldLineNumber,
    int? NewLineNumber,
    string Text,
    string? OldText = null);

/// <summary>源码差异结果。</summary>
public sealed record RapidSourceDiff(
    IReadOnlyList<RapidDiffLine> Lines,
    int Added,
    int Removed,
    int Modified)
{
    public bool HasChanges => Added > 0 || Removed > 0 || Modified > 0;
}

/// <summary>
/// 轻量级 RAPID 源码解析器：模块结构、例行程序列表、变量声明、变量/例行程序调用关系、差异比较与语法高亮。
/// 不是完整编译器，仅用于修改前检查与预览。
/// </summary>
public static class RapidSourceParser
{
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "MODULE", "ENDMODULE", "PROC", "ENDPROC", "FUNC", "ENDFUNC", "TRAP", "ENDTRAP",
        "VAR", "PERS", "CONST", "LOCAL", "TASK", "RECORD", "ALIAS", "FOR", "FROM", "TO", "DO",
        "ENDFOR", "IF", "THEN", "ELSEIF", "ELSE", "ENDIF", "WHILE", "ENDWHILE", "TEST", "CASE",
        "ENDTEST", "DEFAULT", "RETURN", "GOTO", "STOP", "EXIT", "CONNECT", "WITH", "ERROR",
        "UNDO", "RETRY", "BACKWARD", "FORWARD", "TRYNEXT", "RAISE", "TRUE", "FALSE", "AND", "OR",
        "NOT", "DIV", "MOD", "XOR"
    };

    /// <summary>词法分析：保留空白、换行与注释，便于语法高亮。</summary>
    public static IReadOnlyList<RapidToken> Tokenize(string source)
    {
        var tokens = new List<RapidToken>();
        if (string.IsNullOrEmpty(source))
        {
            return tokens;
        }

        var line = 1;
        var column = 1;
        var index = 0;
        while (index < source.Length)
        {
            var ch = source[index];
            if (ch == '\r')
            {
                if (index + 1 < source.Length && source[index + 1] == '\n')
                {
                    tokens.Add(new RapidToken(RapidTokenKind.NewLine, "\r\n", line, column));
                    index += 2;
                }
                else
                {
                    tokens.Add(new RapidToken(RapidTokenKind.NewLine, "\r", line, column));
                    index++;
                }

                line++;
                column = 1;
                continue;
            }

            if (ch == '\n')
            {
                tokens.Add(new RapidToken(RapidTokenKind.NewLine, "\n", line, column));
                index++;
                line++;
                column = 1;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                var start = index;
                var startColumn = column;
                while (index < source.Length && char.IsWhiteSpace(source[index]) &&
                       source[index] is not '\r' and not '\n')
                {
                    index++;
                    column++;
                }

                tokens.Add(new RapidToken(RapidTokenKind.Whitespace, source[start..index], line, startColumn));
                continue;
            }

            if (ch == '!')
            {
                var start = index;
                var startColumn = column;
                while (index < source.Length && source[index] is not '\r' and not '\n')
                {
                    index++;
                    column++;
                }

                tokens.Add(new RapidToken(RapidTokenKind.Comment, source[start..index], line, startColumn));
                continue;
            }

            if (ch == '"')
            {
                var start = index;
                var startColumn = column;
                index++;
                column++;
                while (index < source.Length && source[index] != '"' && source[index] is not '\r' and not '\n')
                {
                    index++;
                    column++;
                }

                if (index < source.Length && source[index] == '"')
                {
                    index++;
                    column++;
                }

                tokens.Add(new RapidToken(RapidTokenKind.String, source[start..index], line, startColumn));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = index;
                var startColumn = column;
                while (index < source.Length && (char.IsLetterOrDigit(source[index]) || source[index] == '_'))
                {
                    index++;
                    column++;
                }

                var text = source[start..index];
                var kind = Keywords.Contains(text) ? RapidTokenKind.Keyword : RapidTokenKind.Identifier;
                tokens.Add(new RapidToken(kind, text, line, startColumn));
                continue;
            }

            if (char.IsDigit(ch) ||
                (ch == '.' && index + 1 < source.Length && char.IsDigit(source[index + 1])))
            {
                var start = index;
                var startColumn = column;
                while (index < source.Length && (char.IsDigit(source[index]) || source[index] == '.'))
                {
                    index++;
                    column++;
                }

                if (index < source.Length && (source[index] == 'e' || source[index] == 'E'))
                {
                    index++;
                    column++;
                    if (index < source.Length && (source[index] == '+' || source[index] == '-'))
                    {
                        index++;
                        column++;
                    }

                    while (index < source.Length && char.IsDigit(source[index]))
                    {
                        index++;
                        column++;
                    }
                }

                tokens.Add(new RapidToken(RapidTokenKind.Number, source[start..index], line, startColumn));
                continue;
            }

            if (index + 1 < source.Length)
            {
                var two = source.Substring(index, 2);
                if (two is ":=" or ".." or "<=" or ">=" or "<>" or "==")
                {
                    tokens.Add(new RapidToken(RapidTokenKind.Operator, two, line, column));
                    index += 2;
                    column += 2;
                    continue;
                }
            }

            if (ch is '+' or '-' or '*' or '/' or '=' or '<' or '>' or '\\')
            {
                tokens.Add(new RapidToken(RapidTokenKind.Operator, ch.ToString(), line, column));
            }
            else if (ch is '(' or ')' or '[' or ']' or '{' or '}' or ',' or ';' or ':' or '|' or '&')
            {
                tokens.Add(new RapidToken(RapidTokenKind.Punctuation, ch.ToString(), line, column));
            }
            else
            {
                tokens.Add(new RapidToken(RapidTokenKind.Unknown, ch.ToString(), line, column));
            }

            index++;
            column++;
        }

        return tokens;
    }

    /// <summary>解析模块结构。返回模块信息与语法错误列表。</summary>
    public static RapidParseResult Parse(string source)
    {
        var tokens = Tokenize(source);
        var significant = tokens
            .Where(token => token.Kind is not RapidTokenKind.Whitespace and not RapidTokenKind.NewLine
                and not RapidTokenKind.Comment)
            .ToList();
        var errors = new List<RapidSyntaxError>();
        ValidateBalance(significant, errors);

        var moduleIndex = significant.FindIndex(token =>
            token.Kind == RapidTokenKind.Keyword && token.Text.Equals("MODULE", StringComparison.OrdinalIgnoreCase));
        if (moduleIndex < 0)
        {
            errors.Add(new RapidSyntaxError(1, 1, "缺少 MODULE 声明"));
            return new RapidParseResult(null, errors);
        }

        var moduleToken = significant[moduleIndex];
        var name = moduleIndex + 1 < significant.Count &&
                   significant[moduleIndex + 1].Kind == RapidTokenKind.Identifier
            ? significant[moduleIndex + 1].Text
            : string.Empty;
        if (name.Length == 0)
        {
            errors.Add(new RapidSyntaxError(moduleToken.Line, moduleToken.Column, "MODULE 缺少名称"));
        }

        string? moduleType = null;
        var cursor = moduleIndex + (name.Length > 0 ? 2 : 1);
        if (cursor < significant.Count && significant[cursor].Text == "(")
        {
            var end = FindMatching(significant, cursor, "(", ")");
            if (end > cursor)
            {
                moduleType = string.Join(" ", significant.Skip(cursor + 1).Take(end - cursor - 1)
                    .Select(token => token.Text));
                cursor = end + 1;
            }
        }

        var variables = new List<RapidVariableDeclaration>();
        var routines = new List<RapidRoutineDeclaration>();
        var endModuleLine = significant[^1].Line;
        var foundEndModule = false;

        while (cursor < significant.Count)
        {
            var token = significant[cursor];
            if (IsKeyword(token, "ENDMODULE"))
            {
                endModuleLine = token.Line;
                foundEndModule = true;
                break;
            }

            if (IsKeyword(token, "VAR") || IsKeyword(token, "PERS") || IsKeyword(token, "CONST") ||
                IsKeyword(token, "LOCAL"))
            {
                cursor = ParseVariableBlock(significant, cursor, variables, errors, out _);
                continue;
            }

            if (IsKeyword(token, "PROC") || IsKeyword(token, "FUNC") || IsKeyword(token, "TRAP"))
            {
                cursor = ParseRoutine(significant, cursor, routines, variables, errors);
                continue;
            }

            if (IsKeyword(token, "RECORD"))
            {
                cursor = ParseRecord(significant, cursor, variables, errors);
                continue;
            }

            cursor++;
        }

        if (!foundEndModule)
        {
            errors.Add(new RapidSyntaxError(significant[^1].Line, significant[^1].Column, "缺少 ENDMODULE"));
        }

        var calledRoutines = routines
            .SelectMany(routine => routine.CalledRoutines)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var module = new RapidModuleSyntax(name, moduleType, moduleToken.Line, endModuleLine, routines,
            variables, calledRoutines, tokens);
        return new RapidParseResult(module, errors);
    }

    /// <summary>比较两段 RAPID 源码的差异。</summary>
    public static RapidSourceDiff Diff(string oldText, string newText)
    {
        var oldLines = SplitLines(oldText);
        var newLines = SplitLines(newText);
        var oldCount = oldLines.Length;
        var newCount = newLines.Length;
        var lines = new List<RapidDiffLine>();

        if ((long)oldCount * newCount > 4_000_000)
        {
            for (var i = 0; i < Math.Max(oldCount, newCount); i++)
            {
                var oldLine = i < oldCount ? oldLines[i] : null;
                var newLine = i < newCount ? newLines[i] : null;
                if (oldLine == newLine)
                {
                    lines.Add(new RapidDiffLine(RapidDiffKind.Unchanged, i + 1, i + 1, newLine ?? string.Empty));
                }
                else if (oldLine is null)
                {
                    lines.Add(new RapidDiffLine(RapidDiffKind.Added, null, i + 1, newLine!));
                }
                else if (newLine is null)
                {
                    lines.Add(new RapidDiffLine(RapidDiffKind.Removed, i + 1, null, oldLine));
                }
                else
                {
                    lines.Add(new RapidDiffLine(RapidDiffKind.Modified, i + 1, i + 1, newLine, oldLine));
                }
            }

            return Summarize(lines);
        }

        var lcs = new int[oldCount + 1, newCount + 1];
        for (var i = oldCount - 1; i >= 0; i--)
        {
            for (var j = newCount - 1; j >= 0; j--)
            {
                lcs[i, j] = oldLines[i] == newLines[j]
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var raw = new List<RapidDiffLine>();
        int oi = 0, nj = 0;
        while (oi < oldCount && nj < newCount)
        {
            if (oldLines[oi] == newLines[nj])
            {
                raw.Add(new RapidDiffLine(RapidDiffKind.Unchanged, oi + 1, nj + 1, newLines[nj]));
                oi++;
                nj++;
            }
            else if (lcs[oi + 1, nj] >= lcs[oi, nj + 1])
            {
                raw.Add(new RapidDiffLine(RapidDiffKind.Removed, oi + 1, null, oldLines[oi]));
                oi++;
            }
            else
            {
                raw.Add(new RapidDiffLine(RapidDiffKind.Added, null, nj + 1, newLines[nj]));
                nj++;
            }
        }

        while (oi < oldCount)
        {
            raw.Add(new RapidDiffLine(RapidDiffKind.Removed, oi + 1, null, oldLines[oi++]));
        }

        while (nj < newCount)
        {
            raw.Add(new RapidDiffLine(RapidDiffKind.Added, null, nj + 1, newLines[nj++]));
        }

        // 把相邻的删除+新增合并为修改，便于预览
        for (var i = 0; i < raw.Count; i++)
        {
            if (raw[i].Kind == RapidDiffKind.Removed && i + 1 < raw.Count &&
                raw[i + 1].Kind == RapidDiffKind.Added)
            {
                var removed = raw[i];
                var added = raw[i + 1];
                lines.Add(new RapidDiffLine(RapidDiffKind.Modified, removed.OldLineNumber,
                    added.NewLineNumber, added.Text, removed.Text));
                i++;
                continue;
            }

            lines.Add(raw[i]);
        }

        return Summarize(lines);
    }

    private static RapidSourceDiff Summarize(List<RapidDiffLine> lines) => new(
        lines,
        lines.Count(line => line.Kind == RapidDiffKind.Added),
        lines.Count(line => line.Kind == RapidDiffKind.Removed),
        lines.Count(line => line.Kind == RapidDiffKind.Modified));

    private static string[] SplitLines(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

    private static void ValidateBalance(List<RapidToken> tokens, List<RapidSyntaxError> errors)
    {
        var pairs = new Dictionary<string, string>
        {
            ["("] = ")", ["["] = "]", ["{"] = "}"
        };
        var stack = new Stack<RapidToken>();
        foreach (var token in tokens)
        {
            if (token.Kind != RapidTokenKind.Punctuation)
            {
                continue;
            }

            if (pairs.ContainsKey(token.Text))
            {
                stack.Push(token);
            }
            else if (token.Text is ")" or "]" or "}")
            {
                if (stack.Count == 0 || pairs[stack.Peek().Text] != token.Text)
                {
                    errors.Add(new RapidSyntaxError(token.Line, token.Column, $"多余的 '{token.Text}'"));
                }
                else
                {
                    stack.Pop();
                }
            }
        }

        while (stack.Count > 0)
        {
            var token = stack.Pop();
            errors.Add(new RapidSyntaxError(token.Line, token.Column,
                $"'{token.Text}' 缺少匹配的 '{pairs[token.Text]}'"));
        }
    }

    private static int ParseVariableBlock(List<RapidToken> tokens, int cursor,
        List<RapidVariableDeclaration> variables, List<RapidSyntaxError> errors, out int startLine)
    {
        startLine = tokens[cursor].Line;
        var storageParts = new List<string>();
        while (cursor < tokens.Count &&
               (IsKeyword(tokens[cursor], "LOCAL") || IsKeyword(tokens[cursor], "VAR") ||
                IsKeyword(tokens[cursor], "PERS") || IsKeyword(tokens[cursor], "CONST")))
        {
            storageParts.Add(tokens[cursor].Text.ToUpperInvariant());
            cursor++;
            if (storageParts[^1] is "VAR" or "PERS" or "CONST")
            {
                break;
            }
        }

        if (cursor >= tokens.Count || tokens[cursor].Kind != RapidTokenKind.Identifier)
        {
            errors.Add(new RapidSyntaxError(tokens[Math.Max(0, cursor - 1)].Line,
                tokens[Math.Max(0, cursor - 1)].Column, "变量声明缺少数据类型"));
            return cursor;
        }

        var dataType = tokens[cursor].Text;
        cursor++;
        var storage = string.Join(' ', storageParts);

        while (cursor < tokens.Count)
        {
            if (tokens[cursor].Kind != RapidTokenKind.Identifier)
            {
                break;
            }

            var name = tokens[cursor].Text;
            var line = tokens[cursor].Line;
            cursor++;
            string? dimensions = null;
            if (cursor < tokens.Count && tokens[cursor].Text == "{")
            {
                var end = FindMatching(tokens, cursor, "{", "}");
                if (end > cursor)
                {
                    dimensions = string.Join(" ", tokens.Skip(cursor + 1).Take(end - cursor - 1)
                        .Select(token => token.Text));
                    cursor = end + 1;
                }
            }

            string? initial = null;
            if (cursor < tokens.Count && tokens[cursor].Text == ":=")
            {
                cursor++;
                var start = cursor;
                while (cursor < tokens.Count && tokens[cursor].Text != ";" && tokens[cursor].Text != ",")
                {
                    cursor++;
                }

                initial = string.Join(" ", tokens.Skip(start).Take(cursor - start).Select(t => t.Text));
            }

            variables.Add(new RapidVariableDeclaration(name, dataType, storage, dimensions, line, initial));

            if (cursor < tokens.Count && tokens[cursor].Text == ",")
            {
                cursor++;
                continue;
            }

            break;
        }

        if (cursor < tokens.Count && tokens[cursor].Text == ";")
        {
            cursor++;
        }

        return cursor;
    }

    private static int ParseRoutine(List<RapidToken> tokens, int cursor, List<RapidRoutineDeclaration> routines,
        List<RapidVariableDeclaration> moduleVariables, List<RapidSyntaxError> errors)
    {
        var kindToken = tokens[cursor];
        var kind = IsKeyword(kindToken, "PROC")
            ? RapidRoutineKind.Procedure
            : IsKeyword(kindToken, "FUNC")
                ? RapidRoutineKind.Function
                : RapidRoutineKind.Trap;
        cursor++;

        string? returnType = null;
        if (kind == RapidRoutineKind.Function)
        {
            if (cursor < tokens.Count && tokens[cursor].Kind == RapidTokenKind.Identifier)
            {
                returnType = tokens[cursor].Text;
                cursor++;
            }
        }

        if (cursor >= tokens.Count || tokens[cursor].Kind != RapidTokenKind.Identifier)
        {
            errors.Add(new RapidSyntaxError(kindToken.Line, kindToken.Column, "例行程序缺少名称"));
            return cursor;
        }

        var name = tokens[cursor].Text;
        var startLine = kindToken.Line;
        cursor++;

        var parameters = new List<string>();
        if (cursor < tokens.Count && tokens[cursor].Text == "(")
        {
            var end = FindMatching(tokens, cursor, "(", ")");
            if (end > cursor)
            {
                parameters.AddRange(tokens.Skip(cursor + 1).Take(end - cursor - 1)
                    .Where(token => token.Kind == RapidTokenKind.Identifier)
                    .Select(token => token.Text));
                cursor = end + 1;
            }
        }

        var endKeyword = kind switch
        {
            RapidRoutineKind.Procedure => "ENDPROC",
            RapidRoutineKind.Function => "ENDFUNC",
            _ => "ENDTRAP"
        };

        var locals = new List<RapidVariableDeclaration>();
        var calls = new List<string>();
        var endLine = startLine;
        var foundEnd = false;
        var bodyStart = cursor;

        while (cursor < tokens.Count)
        {
            var token = tokens[cursor];
            if (IsKeyword(token, endKeyword))
            {
                endLine = token.Line;
                cursor++;
                foundEnd = true;
                break;
            }

            if (IsKeyword(token, "VAR") || IsKeyword(token, "PERS") || IsKeyword(token, "CONST") ||
                IsKeyword(token, "LOCAL"))
            {
                cursor = ParseVariableBlock(tokens, cursor, locals, errors, out _);
                continue;
            }

            if (token.Kind == RapidTokenKind.Identifier &&
                !string.Equals(token.Text, name, StringComparison.OrdinalIgnoreCase) &&
                !Keywords.Contains(token.Text) && cursor + 1 < tokens.Count)
            {
                var next = tokens[cursor + 1].Text;
                var previous = cursor > 0 ? tokens[cursor - 1] : null;
                var isDeclarationContext = previous is not null &&
                    (IsKeyword(previous, "FUNC") || IsKeyword(previous, "PROC") ||
                     IsKeyword(previous, "TRAP") || IsKeyword(previous, "VAR") ||
                     IsKeyword(previous, "PERS") || IsKeyword(previous, "CONST"));
                var isParenCall = next == "(" && !isDeclarationContext;
                // RAPID 过程调用通常不带括号：MoveL p1, v100, z10, myTool;
                var isStatementStart = cursor == bodyStart ||
                    previous is not null &&
                    (previous.Text == ";" || previous.Text == "{" ||
                     IsKeyword(previous, "THEN") || IsKeyword(previous, "ELSE") ||
                     IsKeyword(previous, "ELSEIF") || IsKeyword(previous, "DO"));
                var isBareCall = isStatementStart &&
                    next is not (":=" or "=" or "," or ";" or ")" or "." or "[" or "]" or
                        "+" or "-" or "*" or "/" or ":" or "{" or "}");
                if (isParenCall || isBareCall)
                {
                    calls.Add(token.Text);
                }
            }

            cursor++;
        }

        if (!foundEnd)
        {
            errors.Add(new RapidSyntaxError(startLine, 1, $"例行程序 {name} 缺少 {endKeyword}"));
        }

        var distinctCalls = calls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        routines.Add(new RapidRoutineDeclaration(name, kind, returnType, startLine, endLine,
            locals, distinctCalls, parameters));
        return cursor;
    }

    private static int ParseRecord(List<RapidToken> tokens, int cursor, List<RapidVariableDeclaration> variables,
        List<RapidSyntaxError> errors)
    {
        var recordToken = tokens[cursor];
        cursor++;
        if (cursor >= tokens.Count || tokens[cursor].Kind != RapidTokenKind.Identifier)
        {
            errors.Add(new RapidSyntaxError(recordToken.Line, recordToken.Column, "RECORD 缺少名称"));
            return cursor;
        }

        var name = tokens[cursor].Text;
        var line = tokens[cursor].Line;
        cursor++;
        var end = cursor;
        while (end < tokens.Count && tokens[end].Text != ";")
        {
            end++;
        }

        var fields = string.Join(" ", tokens.Skip(cursor).Take(end - cursor).Select(token => token.Text));
        variables.Add(new RapidVariableDeclaration(name, "RECORD", "RECORD", null, line, fields));
        return end < tokens.Count ? end + 1 : end;
    }

    private static int FindMatching(List<RapidToken> tokens, int start, string open, string close)
    {
        var depth = 0;
        for (var i = start; i < tokens.Count; i++)
        {
            if (tokens[i].Text == open)
            {
                depth++;
            }
            else if (tokens[i].Text == close)
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static bool IsKeyword(RapidToken token, string keyword) =>
        token.Kind == RapidTokenKind.Keyword &&
        token.Text.Equals(keyword, StringComparison.OrdinalIgnoreCase);
}

/// <summary>RAPID 语法高亮：把源码或词法单元转换为带 CSS class 的 HTML。</summary>
public static class RapidSyntaxHighlighter
{
    /// <summary>把 RAPID 源码转换为 HTML（token 包裹在 span class="rapid-xxx" 中）。</summary>
    public static string ToHtml(string source)
    {
        var builder = new StringBuilder();
        foreach (var token in RapidSourceParser.Tokenize(source))
        {
            var css = token.Kind switch
            {
                RapidTokenKind.Keyword => "rapid-keyword",
                RapidTokenKind.Identifier => "rapid-identifier",
                RapidTokenKind.Number => "rapid-number",
                RapidTokenKind.String => "rapid-string",
                RapidTokenKind.Comment => "rapid-comment",
                RapidTokenKind.Operator => "rapid-operator",
                RapidTokenKind.Punctuation => "rapid-punctuation",
                RapidTokenKind.NewLine => "rapid-newline",
                _ => "rapid-whitespace"
            };
            builder.Append("<span class=\"").Append(css).Append("\">")
                .Append(WebUtility.HtmlEncode(token.Text)).Append("</span>");
        }

        return builder.ToString();
    }
}
