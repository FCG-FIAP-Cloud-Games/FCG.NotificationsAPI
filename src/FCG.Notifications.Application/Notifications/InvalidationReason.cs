namespace FCG.Notifications.Application.Notifications;

/// <summary>
/// Motivo estável pelo qual um UserCreatedEvent foi rejeitado. Nunca carrega
/// dados pessoais: pode ser logado e devolvido ao chamador sem restrição.
/// </summary>
public enum MotivoInvalidacao
{
    JsonInvalido,
    EventIdVazio,
    CorrelationIdVazio,
    UserIdVazio,
    NomeVazio,
    EmailVazio,
    EmailInvalido,
    DataOcorrenciaInvalida,
    VersaoNaoSuportada
}