using Acornima;
using Acornima.Ast;
using Jint;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime;
using OhMyLockScreen.Shared.Models.Scripting;

namespace OhMyLockScreen.Services.Scripting.Drivers;

internal static class JsDriverDiagnostics
{
    public static JsDriverError Describe(Exception error, bool initializing, Engine? engine, string? script, JsValue? converterSource)
    {
        var kind = error switch
        {
            ScriptPreparationException => JsDriverErrorKind.Syntax,
            MemoryLimitExceededException or StatementsCountOverflowException or RecursionDepthOverflowException
                or TimeoutException => JsDriverErrorKind.Limit,
            _ => initializing ? JsDriverErrorKind.Initialization : JsDriverErrorKind.Runtime
        };
        var message = error.Message;
        int? line = null;
        int? column = null;
        if (error.InnerException is SyntaxErrorException syntax)
        {
            message = syntax.Description;
            line = syntax.LineNumber;
            column = syntax.Column + 1;
        }
        else if (error is JavaScriptException js && js.Location.SourceFile == "driver.js")
        {
            line = js.Location.Start.Line;
            column = js.Location.Start.Column + 1;
        }
        else if (converterSource is ScriptFunction function && GetResultExpression(function) is { } expression)
        {
            // 常量返回值可能被优化掉，转换异常发生时引擎已离开函数体。
            line = expression.Location.Start.Line;
            column = expression.Location.Start.Column + 1;
        }
        else
        {
            // 内置库报错时回到用户的调用点。宿主转换和约束异常只有引擎保留的执行位置。
            (line, column) = FindFrame((error as JavaScriptException)?.JavaScriptStackTrace)
                ?? FindFrame(engine?.Advanced.StackTrace) ?? (null, null);
        }

        if (line.HasValue && script != null)
        {
            // PrepareScript 在正文前后各加了一行。缺少闭合符时解析器可能指向包装的末尾。
            var count = 0;
            var lastLength = 0;
            foreach (var part in script.AsSpan().EnumerateLines())
            {
                count++;
                lastLength = part.Length;
            }

            line--;
            if (line > count)
            {
                line = count;
                column = lastLength + 1;
            }
            if (line < 1)
            {
                line = column = null;
            }
        }

        return new JsDriverError(kind, message.Length <= 512 ? message : message[..512], line, column);
    }

    private static Expression? GetResultExpression(ScriptFunction function)
    {
        var body = function.FunctionDeclaration?.Body;
        if (body?.Location.SourceFile != "driver.js") return null;
        return body switch
        {
            Expression expression => expression,
            BlockStatement { Body: [ReturnStatement statement] } => statement.Argument,
            _ => null
        };
    }

    private static (int? Line, int? Column)? FindFrame(string? stack)
    {
        const string file = "driver.js:";
        foreach (var frame in stack.AsSpan().EnumerateLines())
        {
            var index = frame.LastIndexOf(file, StringComparison.Ordinal);
            if (index < 0) continue;

            var location = frame[(index + file.Length)..].TrimEnd(')');
            var separator = location.IndexOf(':');
            if (separator > 0 && int.TryParse(location[..separator], out var line) && line > 1
                && int.TryParse(location[(separator + 1)..], out var column) && column > 0)
            {
                return (line, column);
            }
        }
        return null;
    }
}
