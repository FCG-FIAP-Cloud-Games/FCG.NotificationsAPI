using System.Text;
using System.Text.Json;
using FCG.Notifications.Application.Abstractions;
using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Application.Notifications;
using FCG.Notifications.UnitTests.TestDoubles;

namespace FCG.Notifications.UnitTests;

public class ProcessadorUserCreatedTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly string[] UserCreatedMessageType =
        ["urn:message:FCG.Notifications.Application.Messaging.Contracts:UserCreatedEvent"];

    private static UserCreatedEvent EventoValido() => new(
        EventId: Guid.NewGuid(),
        CorrelationId: Guid.NewGuid(),
        OccurredAt: DateTimeOffset.UtcNow,
        Version: 1,
        UserId: Guid.NewGuid(),
        Name: "Maria da Silva",
        Email: "maria.silva@example.test");

    private static byte[] Serializar(UserCreatedEvent evento) =>
        JsonSerializer.SerializeToUtf8Bytes(evento, Web);

    private static UserCreatedEvent EventoInvalido(MotivoInvalidacao motivo) => motivo switch
    {
        MotivoInvalidacao.EventIdVazio => EventoValido() with { EventId = Guid.Empty },
        MotivoInvalidacao.CorrelationIdVazio => EventoValido() with { CorrelationId = Guid.Empty },
        MotivoInvalidacao.UserIdVazio => EventoValido() with { UserId = Guid.Empty },
        MotivoInvalidacao.NomeVazio => EventoValido() with { Name = "  " },
        MotivoInvalidacao.EmailVazio => EventoValido() with { Email = string.Empty },
        MotivoInvalidacao.EmailInvalido => EventoValido() with { Email = "isto-nao-e-email" },
        MotivoInvalidacao.DataOcorrenciaInvalida => EventoValido() with { OccurredAt = default },
        MotivoInvalidacao.VersaoNaoSuportada => EventoValido() with { Version = 2 },
        _ => throw new ArgumentOutOfRangeException(nameof(motivo), motivo, "Motivo sem evento de teste.")
    };

    private sealed class Cenario
    {
        public Cenario(INotificationSender sender)
        {
            Processador = new ProcessadorUserCreated(new WelcomeEmailService(sender), Emails, Idempotencia, Log);
        }

        public InMemoryUserEmailRepository Emails { get; } = new();

        public InMemoryIdempotencyStore Idempotencia { get; } = new();

        public ListLogger<ProcessadorUserCreated> Log { get; } = new();

        public ProcessadorUserCreated Processador { get; }
    }

    [Fact]
    public async Task Evento_valido_envia_boas_vindas_grava_projecao_e_conclui()
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);
        var evento = EventoValido();

        var resultado = await cenario.Processador.ProcessarAsync(Serializar(evento), TestContext.Current.CancellationToken);

        Assert.Equal(StatusProcessamento.Processado, resultado.Status);
        Assert.Equal(evento.EventId, resultado.EventId);
        Assert.Equal(evento.CorrelationId, resultado.CorrelationId);
        Assert.Null(resultado.Motivo);
        Assert.Equal(1, sender.SendCount);
        Assert.Equal(evento.Email, sender.LastMessage?.Recipient);
        Assert.Equal("Bem-vindo à FCG!", sender.LastMessage?.Subject);
        Assert.Contains("Maria da Silva", sender.LastMessage?.Body);
        Assert.Equal(evento.Email, await cenario.Emails.GetEmailAsync(evento.UserId, TestContext.Current.CancellationToken));
        Assert.True(cenario.Idempotencia.EstaConcluido(evento.EventId, ConsumerNames.UserCreated));
    }

    [Fact]
    public async Task Evento_duplicado_nao_envia_uma_segunda_vez()
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);
        var corpo = Serializar(EventoValido());

        var primeiro = await cenario.Processador.ProcessarAsync(corpo, TestContext.Current.CancellationToken);
        var segundo = await cenario.Processador.ProcessarAsync(corpo, TestContext.Current.CancellationToken);

        Assert.Equal(StatusProcessamento.Processado, primeiro.Status);
        Assert.Equal(StatusProcessamento.Duplicado, segundo.Status);
        Assert.Equal(primeiro.EventId, segundo.EventId);
        Assert.Equal(primeiro.CorrelationId, segundo.CorrelationId);
        Assert.Equal(1, sender.SendCount);
    }

    [Theory]
    [InlineData(MotivoInvalidacao.EventIdVazio)]
    [InlineData(MotivoInvalidacao.CorrelationIdVazio)]
    [InlineData(MotivoInvalidacao.UserIdVazio)]
    [InlineData(MotivoInvalidacao.NomeVazio)]
    [InlineData(MotivoInvalidacao.EmailVazio)]
    [InlineData(MotivoInvalidacao.EmailInvalido)]
    [InlineData(MotivoInvalidacao.DataOcorrenciaInvalida)]
    [InlineData(MotivoInvalidacao.VersaoNaoSuportada)]
    public async Task Evento_fora_do_contrato_e_rejeitado_sem_envio_nem_gravacao(MotivoInvalidacao motivo)
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);
        var evento = EventoInvalido(motivo);

        var resultado = await cenario.Processador.ProcessarAsync(Serializar(evento), TestContext.Current.CancellationToken);

        Assert.Equal(StatusProcessamento.Invalido, resultado.Status);
        Assert.Equal(motivo, resultado.Motivo);
        Assert.Equal(0, sender.SendCount);
        Assert.Equal(0, cenario.Idempotencia.Total);
        Assert.Null(await cenario.Emails.GetEmailAsync(evento.UserId, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"eventId\":\"isto-nao-e-guid\"}")]
    public async Task Corpo_ilegivel_e_rejeitado_como_json_invalido(string corpo)
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);

        var resultado = await cenario.Processador.ProcessarAsync(
            Encoding.UTF8.GetBytes(corpo),
            TestContext.Current.CancellationToken);

        Assert.Equal(StatusProcessamento.Invalido, resultado.Status);
        Assert.Equal(MotivoInvalidacao.JsonInvalido, resultado.Motivo);
        Assert.Equal(0, sender.SendCount);
        Assert.Equal(0, cenario.Idempotencia.Total);
    }

    [Fact]
    public async Task Objeto_vazio_e_rejeitado_pelo_primeiro_campo_obrigatorio()
    {
        var cenario = new Cenario(new RecordingNotificationSender());

        var resultado = await cenario.Processador.ProcessarAsync(
            Encoding.UTF8.GetBytes("{}"),
            TestContext.Current.CancellationToken);

        Assert.Equal(StatusProcessamento.Invalido, resultado.Status);
        Assert.Equal(MotivoInvalidacao.EventIdVazio, resultado.Motivo);
    }

    [Fact]
    public async Task Aceita_o_envelope_do_masstransit()
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);
        var evento = EventoValido();
        var envelope = JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                messageType = UserCreatedMessageType,
                message = evento
            },
            Web);

        var resultado = await cenario.Processador.ProcessarAsync(envelope, TestContext.Current.CancellationToken);

        Assert.Equal(StatusProcessamento.Processado, resultado.Status);
        Assert.Equal(evento.EventId, resultado.EventId);
        Assert.Equal(evento.Email, sender.LastMessage?.Recipient);
    }

    [Fact]
    public async Task Falha_transitoria_no_envio_libera_a_reserva_e_permite_nova_tentativa()
    {
        var sender = new FlakyNotificationSender();
        var cenario = new Cenario(sender);
        var evento = EventoValido();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => cenario.Processador.ProcessarAsync(evento, TestContext.Current.CancellationToken));

        Assert.Equal(1, cenario.Idempotencia.Aborts);
        Assert.False(cenario.Idempotencia.EstaConcluido(evento.EventId, ConsumerNames.UserCreated));
        Assert.Equal(0, cenario.Idempotencia.Total);

        var resultado = await cenario.Processador.ProcessarAsync(evento, TestContext.Current.CancellationToken);

        Assert.Equal(StatusProcessamento.Processado, resultado.Status);
        Assert.Equal(2, sender.Attempts);
        Assert.True(cenario.Idempotencia.EstaConcluido(evento.EventId, ConsumerNames.UserCreated));
    }

    [Fact]
    public async Task Evento_em_processamento_por_outra_execucao_e_falha_transitoria_sem_liberar_a_reserva_alheia()
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);
        var evento = EventoValido();

        await cenario.Idempotencia.TryBeginAsync(
            evento.EventId,
            ConsumerNames.UserCreated,
            TestContext.Current.CancellationToken);

        var erro = await Assert.ThrowsAsync<ProcessamentoEmAndamentoException>(
            () => cenario.Processador.ProcessarAsync(evento, TestContext.Current.CancellationToken));

        Assert.Equal(evento.EventId, erro.EventId);
        Assert.Equal(0, sender.SendCount);
        Assert.Equal(0, cenario.Idempotencia.Aborts);
        Assert.Equal(1, cenario.Idempotencia.Total);
    }

    [Fact]
    public async Task Logs_trazem_os_ids_e_nunca_nome_ou_email()
    {
        var cenario = new Cenario(new RecordingNotificationSender());
        var evento = EventoValido();
        var corpo = Serializar(evento);

        await cenario.Processador.ProcessarAsync(corpo, TestContext.Current.CancellationToken);
        await cenario.Processador.ProcessarAsync(corpo, TestContext.Current.CancellationToken);
        await cenario.Processador.ProcessarAsync(
            Serializar(evento with { EventId = Guid.NewGuid(), Email = "email-invalido" }),
            TestContext.Current.CancellationToken);

        var logs = string.Join('\n', cenario.Log.Mensagens);

        Assert.Contains(evento.EventId.ToString(), logs);
        Assert.Contains(evento.CorrelationId.ToString(), logs);
        Assert.DoesNotContain("Maria", logs);
        Assert.DoesNotContain("maria.silva", logs);
        Assert.DoesNotContain("email-invalido", logs);

        Assert.Contains(cenario.Log.Scopes, scope =>
            scope is Dictionary<string, object> valores &&
            valores["EventId"].Equals(evento.EventId) &&
            valores["CorrelationId"].Equals(evento.CorrelationId));

        foreach (var item in cenario.Log.Scopes)
        {
            var escopo = Assert.IsType<Dictionary<string, object>>(item);
            Assert.DoesNotContain("Maria", string.Join(" ", escopo.Values));
            Assert.DoesNotContain("maria.silva", string.Join(" ", escopo.Values));
        }
    }
}
