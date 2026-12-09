using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OhMyLockScreen.Services.WebView;

/// <summary>安全求值 Wallpaper Engine project.json 属性的 condition 显示条件表达式。</summary>
public static class WallpaperEngineConditionEvaluator
{
    private const int MaxTokens = 512;
    private const int MaxDepth = 32;

    public static bool Evaluate(string? condition, IReadOnlyDictionary<string, JsonElement> values)
    {
        if (string.IsNullOrWhiteSpace(condition))
        {
            return true;
        }

        // 按官方规范，condition 不可使用 $ 字符。
        if (condition.Contains('$'))
        {
            return true;
        }

        try
        {
            var tokens = Tokenize(condition);
            if (tokens == null || tokens.Count == 0)
            {
                return true;
            }

            var parser = new Parser(tokens, values);
            var value = parser.ParseExpression();
            if (!parser.IsAtEnd)
            {
                return true;
            }

            return value.ToBoolean();
        }
        catch (ConditionSyntaxException)
        {
            // 按 Wallpaper Engine 规范，无法解析的条件将被忽略并保持属性可见。
            return true;
        }
    }

    private enum TokenKind
    {
        Identifier,
        String,
        Number,
        True,
        False,
        Null,
        Undefined,
        Dot,
        Comma,
        LParen,
        RParen,
        LBracket,
        RBracket,
        Question,
        Colon,
        Not,
        Plus,
        Minus,
        Eq,
        Neq,
        StrictEq,
        StrictNeq,
        Lt,
        Lte,
        Gt,
        Gte,
        And,
        Or,
        Eof
    }

    private readonly record struct Token(TokenKind Kind, string Text);

    private sealed class ConditionSyntaxException : Exception;

    private static List<Token>? Tokenize(string input)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < input.Length)
        {
            if (tokens.Count >= MaxTokens)
            {
                throw new ConditionSyntaxException();
            }

            var ch = input[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (ch is '"' or '\'')
            {
                var quote = ch;
                i++;
                var sb = new StringBuilder();
                var closed = false;
                while (i < input.Length)
                {
                    var cur = input[i++];
                    if (cur == '\\' && i < input.Length)
                    {
                        var esc = input[i++];
                        sb.Append(esc switch
                        {
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            '\\' => '\\',
                            '\'' => '\'',
                            '"' => '"',
                            _ => esc
                        });
                        continue;
                    }

                    if (cur == quote)
                    {
                        closed = true;
                        break;
                    }

                    sb.Append(cur);
                }

                if (!closed)
                {
                    throw new ConditionSyntaxException();
                }

                tokens.Add(new Token(TokenKind.String, sb.ToString()));
                continue;
            }

            if (char.IsDigit(ch))
            {
                var start = i;
                var hasDot = false;
                while (i < input.Length && (char.IsDigit(input[i]) || (!hasDot && input[i] == '.')))
                {
                    if (input[i] == '.')
                    {
                        hasDot = true;
                    }

                    i++;
                }

                tokens.Add(new Token(TokenKind.Number, input[start..i]));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                while (i < input.Length && (char.IsLetterOrDigit(input[i]) || input[i] == '_'))
                {
                    i++;
                }

                var ident = input[start..i];
                var kind = ident switch
                {
                    "true" => TokenKind.True,
                    "false" => TokenKind.False,
                    "null" => TokenKind.Null,
                    "undefined" => TokenKind.Undefined,
                    _ => TokenKind.Identifier
                };
                tokens.Add(new Token(kind, ident));
                continue;
            }

            if (i + 2 < input.Length)
            {
                var three = input.AsSpan(i, 3);
                if (three.SequenceEqual("==="))
                {
                    tokens.Add(new Token(TokenKind.StrictEq, "==="));
                    i += 3;
                    continue;
                }

                if (three.SequenceEqual("!=="))
                {
                    tokens.Add(new Token(TokenKind.StrictNeq, "!=="));
                    i += 3;
                    continue;
                }
            }

            if (i + 1 < input.Length)
            {
                var two = input.AsSpan(i, 2);
                TokenKind? twoKind = two switch
                {
                    "==" => TokenKind.Eq,
                    "!=" => TokenKind.Neq,
                    "<=" => TokenKind.Lte,
                    ">=" => TokenKind.Gte,
                    "&&" => TokenKind.And,
                    "||" => TokenKind.Or,
                    _ => null
                };
                if (twoKind.HasValue)
                {
                    tokens.Add(new Token(twoKind.Value, two.ToString()));
                    i += 2;
                    continue;
                }
            }

            TokenKind? singleKind = ch switch
            {
                '.' => TokenKind.Dot,
                ',' => TokenKind.Comma,
                '(' => TokenKind.LParen,
                ')' => TokenKind.RParen,
                '[' => TokenKind.LBracket,
                ']' => TokenKind.RBracket,
                '?' => TokenKind.Question,
                ':' => TokenKind.Colon,
                '!' => TokenKind.Not,
                '+' => TokenKind.Plus,
                '-' => TokenKind.Minus,
                '<' => TokenKind.Lt,
                '>' => TokenKind.Gt,
                _ => null
            };
            if (!singleKind.HasValue)
            {
                throw new ConditionSyntaxException();
            }

            tokens.Add(new Token(singleKind.Value, ch.ToString()));
            i++;
        }

        tokens.Add(new Token(TokenKind.Eof, string.Empty));
        return tokens;
    }

    private enum ValueKind
    {
        Undefined,
        Null,
        Bool,
        Number,
        String,
        PropertyRef,
        StringArray
    }

    private readonly record struct EvalValue(
        ValueKind Kind,
        bool BoolValue = false,
        double NumberValue = 0,
        string? StringValue = null,
        string[]? ArrayValue = null)
    {
        public static EvalValue Undefined => new(ValueKind.Undefined);
        public static EvalValue Null => new(ValueKind.Null);
        public static EvalValue FromBool(bool v) => new(ValueKind.Bool, BoolValue: v);
        public static EvalValue FromNumber(double v) => new(ValueKind.Number, NumberValue: v);
        public static EvalValue FromString(string v) => new(ValueKind.String, StringValue: v);
        public static EvalValue FromPropertyRef(string key) => new(ValueKind.PropertyRef, StringValue: key);
        public static EvalValue FromArray(string[] items) => new(ValueKind.StringArray, ArrayValue: items);

        public static EvalValue FromJson(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.True => FromBool(true),
            JsonValueKind.False => FromBool(false),
            JsonValueKind.Number when element.TryGetDouble(out var d) => FromNumber(d),
            JsonValueKind.String => FromString(element.GetString() ?? string.Empty),
            JsonValueKind.Null => Null,
            _ => Undefined
        };

        public bool ToBoolean() => Kind switch
        {
            ValueKind.Undefined or ValueKind.Null => false,
            ValueKind.Bool => BoolValue,
            ValueKind.Number => !double.IsNaN(NumberValue) && NumberValue != 0,
            ValueKind.String => !string.IsNullOrEmpty(StringValue),
            ValueKind.PropertyRef => true,
            ValueKind.StringArray => true,
            _ => false
        };

        public double ToNumber() => Kind switch
        {
            ValueKind.Number => NumberValue,
            ValueKind.Bool => BoolValue ? 1 : 0,
            ValueKind.Null => 0,
            ValueKind.String when string.IsNullOrWhiteSpace(StringValue) => 0,
            ValueKind.String when double.TryParse(StringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => n,
            _ => double.NaN
        };

        public string ToJsString() => Kind switch
        {
            ValueKind.String => StringValue ?? string.Empty,
            ValueKind.Bool => BoolValue ? "true" : "false",
            ValueKind.Number => NumberValue.ToString(CultureInfo.InvariantCulture),
            ValueKind.Null => "null",
            ValueKind.Undefined => "undefined",
            ValueKind.StringArray => string.Join(',', ArrayValue ?? []),
            _ => string.Empty
        };

        public static bool StrictEquals(EvalValue left, EvalValue right)
        {
            if (left.Kind != right.Kind)
            {
                return false;
            }

            return left.Kind switch
            {
                ValueKind.Undefined or ValueKind.Null => true,
                ValueKind.Bool => left.BoolValue == right.BoolValue,
                ValueKind.Number => left.NumberValue == right.NumberValue,
                ValueKind.String => string.Equals(left.StringValue, right.StringValue, StringComparison.Ordinal),
                _ => false
            };
        }

        public static bool LooseEquals(EvalValue left, EvalValue right)
        {
            if (left.Kind == right.Kind)
            {
                return StrictEquals(left, right);
            }

            if ((left.Kind is ValueKind.Null or ValueKind.Undefined)
                && (right.Kind is ValueKind.Null or ValueKind.Undefined))
            {
                return true;
            }

            if (left.Kind == ValueKind.Bool)
            {
                return LooseEquals(FromNumber(left.ToNumber()), right);
            }

            if (right.Kind == ValueKind.Bool)
            {
                return LooseEquals(left, FromNumber(right.ToNumber()));
            }

            if ((left.Kind == ValueKind.Number && right.Kind == ValueKind.String)
                || (left.Kind == ValueKind.String && right.Kind == ValueKind.Number))
            {
                return left.ToNumber() == right.ToNumber();
            }

            return false;
        }
    }

    private sealed class Parser(List<Token> tokens, IReadOnlyDictionary<string, JsonElement> values)
    {
        private int _pos;
        private int _depth;

        public bool IsAtEnd => Current.Kind == TokenKind.Eof;

        private Token Current => tokens[_pos];

        private Token Advance()
        {
            var token = tokens[_pos];
            if (_pos < tokens.Count - 1)
            {
                _pos++;
            }

            return token;
        }

        private bool Match(TokenKind kind)
        {
            if (Current.Kind != kind)
            {
                return false;
            }

            Advance();
            return true;
        }

        private Token Expect(TokenKind kind)
        {
            if (Current.Kind != kind)
            {
                throw new ConditionSyntaxException();
            }

            return Advance();
        }

        public EvalValue ParseExpression()
        {
            Enter();
            try
            {
                return ParseTernary();
            }
            finally
            {
                _depth--;
            }
        }

        private EvalValue ParseTernary()
        {
            var condition = ParseLogicalOr();
            if (!Match(TokenKind.Question))
            {
                return condition;
            }

            var whenTrue = ParseExpression();
            Expect(TokenKind.Colon);
            var whenFalse = ParseExpression();
            return condition.ToBoolean() ? whenTrue : whenFalse;
        }

        private EvalValue ParseLogicalOr()
        {
            var left = ParseLogicalAnd();
            while (Match(TokenKind.Or))
            {
                var right = ParseLogicalAnd();
                left = left.ToBoolean() ? left : right;
            }

            return left;
        }

        private EvalValue ParseLogicalAnd()
        {
            var left = ParseEquality();
            while (Match(TokenKind.And))
            {
                var right = ParseEquality();
                left = left.ToBoolean() ? right : left;
            }

            return left;
        }

        private EvalValue ParseEquality()
        {
            var left = ParseRelational();
            while (Current.Kind is TokenKind.Eq or TokenKind.Neq or TokenKind.StrictEq or TokenKind.StrictNeq)
            {
                var op = Advance().Kind;
                var right = ParseRelational();
                left = op switch
                {
                    TokenKind.Eq => EvalValue.FromBool(EvalValue.LooseEquals(left, right)),
                    TokenKind.Neq => EvalValue.FromBool(!EvalValue.LooseEquals(left, right)),
                    TokenKind.StrictEq => EvalValue.FromBool(EvalValue.StrictEquals(left, right)),
                    TokenKind.StrictNeq => EvalValue.FromBool(!EvalValue.StrictEquals(left, right)),
                    _ => throw new ConditionSyntaxException()
                };
            }

            return left;
        }

        private EvalValue ParseRelational()
        {
            var left = ParseUnary();
            while (Current.Kind is TokenKind.Lt or TokenKind.Lte or TokenKind.Gt or TokenKind.Gte)
            {
                var op = Advance().Kind;
                var right = ParseUnary();
                var cmp = Compare(left, right, op);
                left = EvalValue.FromBool(cmp);
            }

            return left;
        }

        private static bool Compare(EvalValue left, EvalValue right, TokenKind op)
        {
            if (left.Kind == ValueKind.String && right.Kind == ValueKind.String)
            {
                var order = string.CompareOrdinal(left.StringValue, right.StringValue);
                return op switch
                {
                    TokenKind.Lt => order < 0,
                    TokenKind.Lte => order <= 0,
                    TokenKind.Gt => order > 0,
                    TokenKind.Gte => order >= 0,
                    _ => false
                };
            }

            var ln = left.ToNumber();
            var rn = right.ToNumber();
            if (double.IsNaN(ln) || double.IsNaN(rn))
            {
                return false;
            }

            return op switch
            {
                TokenKind.Lt => ln < rn,
                TokenKind.Lte => ln <= rn,
                TokenKind.Gt => ln > rn,
                TokenKind.Gte => ln >= rn,
                _ => false
            };
        }

        private EvalValue ParseUnary()
        {
            if (Match(TokenKind.Not))
            {
                return EvalValue.FromBool(!ParseUnary().ToBoolean());
            }

            if (Match(TokenKind.Minus))
            {
                return EvalValue.FromNumber(-ParseUnary().ToNumber());
            }

            if (Match(TokenKind.Plus))
            {
                return EvalValue.FromNumber(ParseUnary().ToNumber());
            }

            return ParsePostfix();
        }

        private EvalValue ParsePostfix()
        {
            var value = ParsePrimary();
            while (true)
            {
                if (Match(TokenKind.Dot))
                {
                    var member = Expect(TokenKind.Identifier).Text;
                    if (Match(TokenKind.LParen))
                    {
                        var args = ParseArgumentList();
                        value = InvokeMethod(value, member, args);
                    }
                    else
                    {
                        value = ReadMember(value, member);
                    }
                }
                else if (Match(TokenKind.LBracket))
                {
                    var indexExpr = ParseExpression();
                    Expect(TokenKind.RBracket);
                    value = ReadIndex(value, indexExpr);
                }
                else
                {
                    break;
                }
            }

            return value;
        }

        private List<EvalValue> ParseArgumentList()
        {
            var args = new List<EvalValue>();
            if (Match(TokenKind.RParen))
            {
                return args;
            }

            do
            {
                args.Add(ParseExpression());
            } while (Match(TokenKind.Comma));

            Expect(TokenKind.RParen);
            return args;
        }

        private EvalValue ReadMember(EvalValue target, string member)
        {
            if (target.Kind == ValueKind.PropertyRef && string.Equals(member, "value", StringComparison.Ordinal))
            {
                return target.StringValue != null && values.TryGetValue(target.StringValue, out var element)
                    ? EvalValue.FromJson(element)
                    : EvalValue.Undefined;
            }

            if (string.Equals(member, "length", StringComparison.Ordinal))
            {
                return target.Kind switch
                {
                    ValueKind.String => EvalValue.FromNumber((target.StringValue ?? string.Empty).Length),
                    ValueKind.StringArray => EvalValue.FromNumber((target.ArrayValue ?? []).Length),
                    _ => EvalValue.Undefined
                };
            }

            return EvalValue.Undefined;
        }

        private static EvalValue ReadIndex(EvalValue target, EvalValue index)
        {
            var idx = index.ToNumber();
            if (double.IsNaN(idx) || idx < 0 || Math.Truncate(idx) != idx)
            {
                return EvalValue.Undefined;
            }

            var i = (int)idx;
            return target.Kind switch
            {
                ValueKind.StringArray when target.ArrayValue != null && i < target.ArrayValue.Length =>
                    EvalValue.FromString(target.ArrayValue[i]),
                ValueKind.String when target.StringValue != null && i < target.StringValue.Length =>
                    EvalValue.FromString(target.StringValue[i].ToString()),
                _ => EvalValue.Undefined
            };
        }

        private static EvalValue InvokeMethod(EvalValue target, string method, List<EvalValue> args)
        {
            if (target.Kind != ValueKind.String)
            {
                if (target.Kind is ValueKind.Undefined or ValueKind.Null)
                {
                    return method switch
                    {
                        "includes" or "startsWith" or "endsWith" => EvalValue.FromBool(false),
                        "indexOf" => EvalValue.FromNumber(-1),
                        "split" => EvalValue.FromArray([]),
                        _ => throw new ConditionSyntaxException()
                    };
                }

                throw new ConditionSyntaxException();
            }

            var str = target.StringValue ?? string.Empty;
            var firstArg = args.Count > 0 ? args[0].ToJsString() : string.Empty;
            return method switch
            {
                "includes" => EvalValue.FromBool(str.Contains(firstArg, StringComparison.Ordinal)),
                "startsWith" => EvalValue.FromBool(str.StartsWith(firstArg, StringComparison.Ordinal)),
                "endsWith" => EvalValue.FromBool(str.EndsWith(firstArg, StringComparison.Ordinal)),
                "indexOf" => EvalValue.FromNumber(str.IndexOf(firstArg, StringComparison.Ordinal)),
                "split" => EvalValue.FromArray(
                    args.Count == 0
                        ? [str]
                        : firstArg.Length == 0
                            ? str.Select(c => c.ToString()).ToArray()
                            : str.Split(firstArg, StringSplitOptions.None)),
                "toLowerCase" => EvalValue.FromString(str.ToLowerInvariant()),
                "toUpperCase" => EvalValue.FromString(str.ToUpperInvariant()),
                "trim" => EvalValue.FromString(str.Trim()),
                _ => throw new ConditionSyntaxException()
            };
        }

        private EvalValue ParsePrimary()
        {
            var token = Current;
            switch (token.Kind)
            {
                case TokenKind.True:
                    Advance();
                    return EvalValue.FromBool(true);
                case TokenKind.False:
                    Advance();
                    return EvalValue.FromBool(false);
                case TokenKind.Null:
                    Advance();
                    return EvalValue.Null;
                case TokenKind.Undefined:
                    Advance();
                    return EvalValue.Undefined;
                case TokenKind.String:
                    Advance();
                    return EvalValue.FromString(token.Text);
                case TokenKind.Number:
                    Advance();
                    if (!double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                    {
                        throw new ConditionSyntaxException();
                    }

                    return EvalValue.FromNumber(num);
                case TokenKind.Identifier:
                    Advance();
                    // 禁止访问浏览器全局对象（符合 WE 官方文档约束）。
                    if (token.Text is "window" or "Math" or "document" or "globalThis")
                    {
                        throw new ConditionSyntaxException();
                    }

                    return EvalValue.FromPropertyRef(token.Text);
                case TokenKind.LParen:
                    Advance();
                    var inner = ParseExpression();
                    Expect(TokenKind.RParen);
                    return inner;
                default:
                    throw new ConditionSyntaxException();
            }
        }

        private void Enter()
        {
            if (++_depth > MaxDepth)
            {
                throw new ConditionSyntaxException();
            }
        }
    }
}
