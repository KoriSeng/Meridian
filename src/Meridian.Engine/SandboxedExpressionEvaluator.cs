using System.Text.Json;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Meridian.Abstractions.Activities;
using JintEngine = Jint.Engine;

namespace Meridian.Engine;

/// <summary>
/// The immutable data exposed to workflow expressions. Each entry in
/// <see cref="Steps"/> normally contains <c>input</c>, <c>output</c>,
/// <c>status</c> and <c>attempt</c> JSON fields.
/// </summary>
public sealed record ExpressionContext(
    JsonElement Input,
    IReadOnlyDictionary<string, JsonElement> Steps,
    ActorContext Actor,
    Guid TenantId)
{
    public ExpressionContext()
        : this(
            JsonDocument.Parse("{}").RootElement,
            new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            new ActorContext("system", Array.Empty<string>()),
            Guid.Empty)
    {
    }

    public Guid Tenant => TenantId;

    public static ExpressionContext Empty { get; } = new(
        JsonDocument.Parse("{}").RootElement,
        new Dictionary<string, JsonElement>(StringComparer.Ordinal),
        new ActorContext("system", Array.Empty<string>()),
        Guid.Empty);
}

public sealed class ExpressionEvaluationException : Exception
{
    public ExpressionEvaluationException(
        string reason,
        string expression,
        string message,
        Exception? innerException = null)
        : base($"Expression {reason} failure for '{expression}': {message}",
            innerException)
    {
        Reason = reason;
        Expression = expression;
    }

    /// <summary>One of timeout, memory, statement_limit, syntax, type,
    /// runtime, or unknown.</summary>
    public string Reason { get; }

    public string Expression { get; }
}

/// <summary>
/// Hardened Jint expression evaluator. No CLR interop is enabled, only the
/// frozen <c>{ input, steps, actor, tenant }</c> context is exposed, and
/// string compilation (eval/Function) is disabled.
/// </summary>
public sealed class SandboxedExpressionEvaluator
{
    private static readonly object WarmupGate = new();
    private static volatile bool _warmedUp;
    private readonly int _maxStatements;
    private readonly long _memoryLimit;
    private readonly TimeSpan _timeout;

    public SandboxedExpressionEvaluator()
        : this(maxStatements: 500, memoryLimit: 4_000_000,
            timeout: TimeSpan.FromMilliseconds(50))
    {
    }

    /// <summary>
    /// Creates an evaluator with explicit limits. The default constructor is
    /// the production-hardened configuration; this overload exists so tests
    /// can isolate one constraint at a time.
    /// </summary>
    public SandboxedExpressionEvaluator(
        int maxStatements,
        long memoryLimit,
        TimeSpan timeout)
    {
        if (maxStatements < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStatements));
        }

        if (memoryLimit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(memoryLimit));
        }

        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        _maxStatements = maxStatements;
        _memoryLimit = memoryLimit;
        _timeout = timeout;
        WarmUpJit();
    }

    private static void WarmUpJit()
    {
        if (_warmedUp)
        {
            return;
        }

        lock (WarmupGate)
        {
            if (_warmedUp)
            {
                return;
            }

            // Jint's TimeoutInterval is a wall-clock budget that starts when
            // Evaluate is called. Warm the interpreter/JIT once outside the
            // 50 ms budget so a cold process cannot time out a trivial
            // expression before it starts executing.
            const string contextJson = """
                {"input":{"x":1},
                 "steps":{"intake":{"output":{"x":1}}},
                 "actor":{"subject":"warm","roles":[],"displayName":null},
                 "tenant":"11111111-1111-1111-1111-111111111111"}
                """;

            WarmEvaluate(
                BuildScript("true"),
                contextJson);
            WarmEvaluate(
                BuildScript(
                    "(function () {\n" +
                    "var __result = {};\n" +
                    "__result[\"x\"] = (input.x);\n" +
                    "return JSON.stringify(__result);\n" +
                    "})()"),
                contextJson);
            _warmedUp = true;
        }
    }

    private static void WarmEvaluate(string script, string contextJson)
    {
        using var engine = new JintEngine(options => options
            .MaxStatements(10_000)
            .LimitMemory(16_000_000)
            .TimeoutInterval(TimeSpan.FromSeconds(5))
            .Strict()
            .DisableStringCompilation());
        engine.SetValue("__meridian_context_json", contextJson);
        engine.Evaluate(script);
    }

    public bool EvaluateCondition(string expression, ExpressionContext context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        ArgumentNullException.ThrowIfNull(context);

        var script = BuildScript(expression);
        try
        {
            var result = CreateEngine(context).Evaluate(script);
            if (!result.IsBoolean())
            {
                throw new ExpressionEvaluationException(
                    "type",
                    expression,
                    $"Condition must evaluate to a boolean, but got '{Describe(result)}'.");
            }

            return result.AsBoolean();
        }
        catch (ExpressionEvaluationException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw Wrap(expression, exception);
        }
    }

    public JsonElement EvaluateInputMap(
        IReadOnlyDictionary<string, string> inputMap,
        ExpressionContext context)
    {
        ArgumentNullException.ThrowIfNull(inputMap);
        ArgumentNullException.ThrowIfNull(context);

        if (inputMap.Count == 0)
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }

        var assignments = string.Join(
            "\n",
            inputMap.Select(pair =>
                $"__result[{JsonSerializer.Serialize(pair.Key)}] = ({pair.Value});"));
        var script = BuildScript(
            "(function () {\n" +
            "var __result = {};\n" +
            assignments +
            "\nreturn JSON.stringify(__result);\n" +
            "})()");

        try
        {
            var result = CreateEngine(context).Evaluate(script);
            if (result.IsUndefined() || result.IsNull())
            {
                return JsonDocument.Parse("{}").RootElement.Clone();
            }

            if (!result.IsString())
            {
                throw new ExpressionEvaluationException(
                    "type",
                    string.Join(", ", inputMap.Keys),
                    "inputMap did not serialize to a JSON object.");
            }

            using var document = JsonDocument.Parse(result.AsString());
            return document.RootElement.Clone();
        }
        catch (ExpressionEvaluationException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw Wrap(string.Join(", ", inputMap.Keys), exception);
        }
    }

    private JintEngine CreateEngine(ExpressionContext context)
    {
        var engine = new JintEngine(options => options
            .MaxStatements(_maxStatements)
            .LimitMemory(_memoryLimit)
            .TimeoutInterval(_timeout)
            .Strict()
            .DisableStringCompilation());

        var input = context.Input.ValueKind == JsonValueKind.Undefined
            ? JsonDocument.Parse("{}").RootElement
            : context.Input;
        var contextJson = JsonSerializer.Serialize(
            new
            {
                input,
                steps = context.Steps ?? new Dictionary<string, JsonElement>(),
                actor = context.Actor,
                tenant = context.TenantId
            },
            WorkflowJson.Options);

        engine.SetValue("__meridian_context_json", contextJson);
        return engine;
    }

    private static string BuildScript(string body)
    {
        return $$"""
            "use strict";
            const { input, steps, actor, tenant } = (function () {
                var freeze = function (value) {
                    if (value !== null && typeof value === "object" &&
                        !Object.isFrozen(value)) {
                        Object.freeze(value);
                        var names = Object.getOwnPropertyNames(value);
                        for (var i = 0; i < names.length; i++) {
                            freeze(value[names[i]]);
                        }
                    }
                    return value;
                };
                var context = freeze(
                    JSON.parse(globalThis.__meridian_context_json));
                delete globalThis.__meridian_context_json;
                return context;
            })();
            {{body}}
            """;
    }

    private ExpressionEvaluationException Wrap(
        string expression,
        Exception exception)
    {
        var reason = exception switch
        {
            TimeoutException => "timeout",
            MemoryLimitExceededException => "memory",
            StatementsCountOverflowException => "statement_limit",
            JavaScriptException js when js.Message.Contains(
                "SyntaxError", StringComparison.OrdinalIgnoreCase) => "syntax",
            JavaScriptException js when js.Message.Contains(
                "TypeError", StringComparison.OrdinalIgnoreCase) => "type",
            JavaScriptException => "runtime",
            _ => "unknown"
        };

        var message = exception switch
        {
            TimeoutException =>
                $"execution exceeded the {_timeout.TotalMilliseconds:0} ms time limit.",
            MemoryLimitExceededException => "execution exceeded the sandbox memory limit.",
            StatementsCountOverflowException =>
                "execution exceeded the sandbox statement limit.",
            _ => exception.Message
        };

        return new ExpressionEvaluationException(reason, expression, message, exception);
    }

    private static string Describe(JsValue value) =>
        value.Type.ToString();
}