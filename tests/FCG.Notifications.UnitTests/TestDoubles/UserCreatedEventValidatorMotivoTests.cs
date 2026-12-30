using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Application.Notifications;

namespace FCG.Notifications.UnitTests;

public class UserCreatedEventValidatorMotivoTests
{
    private static UserCreatedEvent EventoValido() => new(
        EventId: Guid.NewGuid(),
        CorrelationId: Guid.NewGuid(),
        OccurredAt: DateTimeOffset.UtcNow,
        Version: 1,
        UserId: Guid.NewGuid(),
        Name: "Maria",
        Email: "maria@example.test");

    [Fact]
    public void Evento_valido_nao_tem_motivo() =>
        Assert.Null(UserCreatedEventValidator.Validate(EventoValido()));

    [Fact]
    public void EventId_vazio_informa_o_motivo() =>
        Assert.Equal(MotivoInvalidacao.EventIdVazio,
            UserCreatedEventValidator.Validate(EventoValido() with { EventId = Guid.Empty }));

    [Fact]
    public void CorrelationId_vazio_informa_o_motivo() =>
        Assert.Equal(MotivoInvalidacao.CorrelationIdVazio,
            UserCreatedEventValidator.Validate(EventoValido() with { CorrelationId = Guid.Empty }));

    [Fact]
    public void UserId_vazio_informa_o_motivo() =>
        Assert.Equal(MotivoInvalidacao.UserIdVazio,
            UserCreatedEventValidator.Validate(EventoValido() with { UserId = Guid.Empty }));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nome_em_branco_informa_o_motivo(string? nome) =>
        Assert.Equal(MotivoInvalidacao.NomeVazio,
            UserCreatedEventValidator.Validate(EventoValido() with { Name = nome! }));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Email_em_branco_informa_o_motivo(string? email) =>
        Assert.Equal(MotivoInvalidacao.EmailVazio,
            UserCreatedEventValidator.Validate(EventoValido() with { Email = email! }));

    [Theory]
    [InlineData("abc")]
    [InlineData("usuario@")]
    [InlineData("dois@@example.test")]
    public void Email_com_formato_invalido_informa_o_motivo(string email) =>
        Assert.Equal(MotivoInvalidacao.EmailInvalido,
            UserCreatedEventValidator.Validate(EventoValido() with { Email = email }));

    [Fact]
    public void Data_de_ocorrencia_padrao_informa_o_motivo() =>
        Assert.Equal(MotivoInvalidacao.DataOcorrenciaInvalida,
            UserCreatedEventValidator.Validate(EventoValido() with { OccurredAt = default }));

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Versao_diferente_de_1_informa_o_motivo(int versao) =>
        Assert.Equal(MotivoInvalidacao.VersaoNaoSuportada,
            UserCreatedEventValidator.Validate(EventoValido() with { Version = versao }));

    [Fact]
    public void IsValid_continua_sem_checar_versao_para_nao_alterar_o_consumer_atual() =>
        Assert.True(UserCreatedEventValidator.IsValid(EventoValido() with { Version = 2 }));
}