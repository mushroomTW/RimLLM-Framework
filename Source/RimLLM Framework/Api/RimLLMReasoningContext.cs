namespace RimLLM_Framework;

/// <summary>
/// 跨回合保留多少推理內容（OpenAI Responses 的 <c>reasoning.context</c>）。
/// 只送往 OpenAI 官方端點；其他供應商沒有這個參數，設定了也會被略過。
/// </summary>
public enum RimLLMReasoningContext
{
    Auto,
    CurrentTurn,
    AllTurns
}
