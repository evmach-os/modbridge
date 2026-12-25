namespace ModBridge.Studio.Rpc;

// ---------------------------------------------------------------------- sugestões de peso (NIVEL-4-E-PLANOS §9.3)
// learning/suggestions usa LearningNameParams ({ name }); o retorno é LearningSuggestionInfo do ModBridge.Scripting.

/// <summary><c>learning/suggestions/accept</c> e <c>learning/suggestions/reject</c>: <c>{ name, id }</c>.</summary>
internal sealed record LearningSuggestionParams(string Name, string Id);
