namespace FlowForge.Expressions;

/// <summary>Ошибка выражения — код EXPR_ERROR (§2). В сообщении не бывает секретов: значения только через $secrets.ref.</summary>
public sealed class ExpressionException(string message) : Exception(message)
{
    public const string ErrorCode = "EXPR_ERROR";
}
