# LAM-11 | Laboratório SQS de Notifications

## Execução no Windows

Use PowerShell 7.4+, Docker Desktop com motor Linux local, .NET 8 e SDK compatível com a solução. O laboratório exige a imagem local `motoserver/moto:5.1.17` do PAY-08. Se ela estiver ausente, obtenha-a previamente do registro de imagens aprovado. O script usa `--pull=never`.

Na raiz de FCG.NotificationsAPI, com a solução restaurada e compilada em Debug:

```powershell
dotnet restore FCG.Notifications.slnx
dotnet build FCG.Notifications.slnx --no-restore -m:1
pwsh -NoProfile -File ./tests/lam11/Lam11.ps1 -Action Verify
```

`Verify` cria o contêiner, executa os cenários com o binário de testes já compilado e remove o contêiner em `finally`. A saída deve incluir as duas linhas de evidência do Moto e a confirmação da remoção. Um teste sem evidência das duas filas falha. Para executar por etapas na mesma sessão:

```powershell
$p = ./tests/lam11/Lam11.ps1 -Action Start
try {
    ./tests/lam11/Lam11.ps1 -Action Run -Project $p
} finally {
    ./tests/lam11/Lam11.ps1 -Action Stop -Project $p
}
```

Use um projeto novo a cada execução. Em caso de interrupção brusca, use `-Action Stop -Project` com o nome exato impresso no início. O script verifica nome, imagem, ID, labels e isolamento antes de operar. Sem comprovação, ele interrompe a operação. Não há limpeza global. A imagem pré-existente permanece no Docker.

## Execução independente do Docker

```powershell
dotnet test tests/FCG.Notifications.Lambda.UnitTests --no-build --filter 'FullyQualifiedName~Lam11Tests' --logger 'console;verbosity=detailed'
```

Sem as variáveis temporárias de `Run`, a suíte reproduz cinco entregas em memória a partir de resultados esperados independentes. Ela verifica os IDs falhos em cada resposta serializada. Esse modo não cria filas e não comprova redrive. Uma falha do Docker em `Verify` não aciona esse modo como alternativa.

## O que o laboratório exercita

O PAY-08 serviu de referência para o Moto Server, boto3 e o redrive após cinco recebimentos. A documentação do [Moto 5.1.17](https://docs.getmoto.org/en/5.1.17/docs/services/lambda.html) lista APIs de mapping e usa contêineres para invocar funções. O laboratório não concede ao Moto acesso ao daemon Docker. A execução automática de uma Lambda .NET com respostas parciais não é assumida.

- O Moto roda em um contêiner descartável com `--network=none`, sem portas publicadas, volumes, perfis, socket Docker ou rede própria. A ponte roda dentro dele via `docker exec -i`. Só aceita loopback, credenciais de teste e o endpoint fixo `http://127.0.0.1:5000`. A entrada do .NET é exclusivamente via streams locais.
- A ponte cria `lam11-<guid>-users` e `lam11-<guid>-payments`, cada uma com sua DLQ. Retenção de 4 e 14 dias, respectivamente para origem e DLQ. O limite de recebimentos é 5. A visibilidade local é 3 s para acelerar o laboratório. Os 30 s da infraestrutura compartilhada permanecem intactos.
- Cada fila produz seu próprio envelope. O teste usa o serializador AWS de entrada e saída e chama `NotificationsFunction.ProcessBatchAsync`, o método do handler que aceita uma fábrica de escopos. O bootstrap e o roteador são reais. A entrada pública com a raiz estática de produção não é substituída nem recebe processadores de teste.
- Os eventos brutos vêm dos exemplos independentes em `SqsEventRouterTests.cs`. O teste verifica EventId, CorrelationId, status, isolamento e descarte dos escopos, além do formato dos logs. ARN desconhecido e processador ausente são cenários negativos em memória. Nenhuma fila adicional é criada.
- A ponte simula o mapping. Valida os IDs e os contadores devolvidos pelo Moto, compara a resposta serializada com o conjunto esperado e exclui apenas os sucessos da respectiva fila local. O sexto poll da origem deve disparar o redrive automático. A ponte não envia mensagens às DLQs.

## Critérios de aceitação

| Fila | Recebimentos por rodada | Falhas por rodada | Corpo esperado na DLQ |
| --- | --- | --- | --- |
| Cadastro | 5, 4, 3, 3, 3 | 4, 3, 3, 3, 3 | Falha persistente, JSON inválido, versão incompatível |
| Pagamento | 4, 2, 2, 2, 2 | 2, 2, 2, 2, 2 | Status ausente e inválido |

O cadastro válido, Approved e Rejected completam uma vez. O segundo cadastro válido falha uma vez e completa na segunda rodada. A saída esperada após conferir os corpos das DLQs e o esvaziamento das origens é:

```text
MOTO users DLQ=3 source=0
MOTO payments DLQ=2 source=0
```

## Evidência da homologação local

Na execução de `Verify` informada pelo responsável pelo laboratório, **4 de 4 testes passaram em aproximadamente 39 segundos**. Esses casos já integram os 126 testes .NET aprovados.

| Fila | Enviadas | Sucessos | Na DLQ | Restantes na origem |
| --- | ---: | ---: | ---: | ---: |
| Cadastro | 5 | 2 | 3 | 0 |
| Pagamento | 4 | 2 | 2 | 0 |

O Moto fez o redrive após cinco recebimentos. A remoção do contêiner foi confirmada. A execução não criou redes nem volumes. Em novas execuções, guarde a saída de `Verify` com as duas contagens e a confirmação da limpeza.

A [homologação na AWS](../../docs/serverless.md) ainda deve verificar o acionamento real dos mappings, IAM, visibilidade, duplicatas, telemetria e comportamento dos processadores definitivos.
