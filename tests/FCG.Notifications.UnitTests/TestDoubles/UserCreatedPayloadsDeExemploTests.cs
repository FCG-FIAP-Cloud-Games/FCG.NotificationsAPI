using FCG.Notifications.Application.Notifications;
using FCG.Notifications.UnitTests.TestDoubles;

namespace FCG.Notifications.UnitTests;

/// <summary>
/// Garante que os arquivos de docs/test-payloads/ continuam coerentes com o processador:
/// quem copiar um payload da documentação obtém o resultado descrito lá.
/// </summary>
public class UserCreatedPayloadsDeExemploTests
{
    [Theory]
    [InlineData("user-created.json")]
    [InlineData("user-created-masstransit-envelope.json")]
    public async Task Payload_valido_e_processado(string arquivo)
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);

        var resultado = await cenario.ProcessarArquivoAsync(arquivo);

        Assert.Equal(StatusProcessamento.Processado, resultado.Status);
        Assert.Equal(1, sender.SendCount);
    }

    [Theory]
    [InlineData("user-created-invalid-email.json", MotivoInvalidacao.EmailInvalido)]
    [InlineData("user-created-invalid-version.json", MotivoInvalidacao.VersaoNaoSuportada)]
    [InlineData("user-created-missing-name.json", MotivoInvalidacao.NomeVazio)]
    public async Task Payload_invalido_e_rejeitado_com_o_motivo_esperado(string arquivo, MotivoInvalidacao motivo)
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);

        var resultado = await cenario.ProcessarArquivoAsync(arquivo);

        Assert.Equal(StatusProcessamento.Invalido, resultado.Status);
        Assert.Equal(motivo, resultado.Motivo);
        Assert.Equal(0, sender.SendCount);
    }

    [Fact]
    public async Task Publicar_o_mesmo_payload_duas_vezes_gera_um_unico_envio()
    {
        var sender = new RecordingNotificationSender();
        var cenario = new Cenario(sender);

        var primeiro = await cenario.ProcessarArquivoAsync("user-created.json");
        var segundo = await cenario.ProcessarArquivoAsync("user-created-duplicate.json");

        Assert.Equal(StatusProcessamento.Processado, primeiro.Status);
        Assert.Equal(StatusProcessamento.Duplicado, segundo.Status);
        Assert.Equal(1, sender.SendCount);
    }

    private sealed class Cenario(RecordingNotificationSender sender)
    {
        private readonly ProcessadorUserCreated _processador = new(
            new WelcomeEmailService(sender),
            new InMemoryUserEmailRepository(),
            new InMemoryIdempotencyStore(),
            new ListLogger<ProcessadorUserCreated>());

        public async Task<ResultadoProcessamento> ProcessarArquivoAsync(string arquivo)
        {
            var caminho = Path.Combine(RepoRoot(), "docs", "test-payloads", arquivo);
            var corpo = await File.ReadAllBytesAsync(caminho, TestContext.Current.CancellationToken);
            return await _processador.ProcessarAsync(corpo, TestContext.Current.CancellationToken);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.GetFiles("*.sln*").Length == 0)
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Raiz da solução não encontrada.");
    }
}
