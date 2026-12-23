# Notifications Lambda • LAM-06

Módulo filho que declara apenas a função. O projeto raiz fornece o provider AWS, as tags padrão, a conta, a região e o backend. Nenhuma leitura de state remoto é necessária neste módulo. A ligação com o ambiente compartilhado depende da decisão do grupo sobre o repositório definitivo.

## Gerar o pacote

Na raiz de FCG.NotificationsAPI, com PowerShell 7.4 ou superior e SDK compatível com net8.0, execute:

```powershell
pwsh -NoProfile -File ./scripts/package-lambda.ps1
```

O script faz restore implícito e publica em Release. Use `-NoRestore` somente após restaurar o projeto com as mesmas dependências. Em caso de erro, interrompa a pipeline e não use um ZIP de uma execução anterior.

O artefato local é `artifacts/notifications-lambda/FCG.Notifications.Lambda.zip`. A ordem das entradas e os timestamps do ZIP são estáveis. Para comparar hashes entre ambientes, mantenha as mesmas versões de SDK, PowerShell, dependências e fontes. O script verifica as DLLs de runtime do manifesto, o framework e o handler do assembly extraído. Não executa a Lambda.

## Integração futura

Passe o ZIP ao executor do Terraform antes do plan e mantenha o mesmo arquivo até a implantação. Forneça o caminho absoluto em `package_path`. O módulo calcula `filebase64sha256` diretamente do ZIP. O SHA-256 exibido pelo script está em hexadecimal.

| Entrada | Origem |
| --- | --- |
| function_name | Nome completo, sugerido `<messaging.prefix>-notifications` |
| environment | `messaging.environment` (lab ou shared) |
| tags | Tags adicionais opcionais. Environment vem do parâmetro environment |
| execution_role_arn | Role da Lambda fornecida pela Infra, com confiança e permissões verificadas pelo responsável |
| user_created_queue_arn | `messaging.queues["notifications-user-created"].arn` |
| payment_processed_queue_arn | `messaging.queues["notifications-payment-processed"].arn` |
| memory_size / timeout | 256 MB e 5 segundos até a revisão na LAM-09 |

Na mesma configuração Terraform, passe as referências das filas diretamente. Entre repositórios, forneça o artefato e os valores do output messaging do ambiente correto. Verifique conta e região no chamador. Versione a referência do módulo ao integrá-lo e mantenha o lock do provider no projeto raiz.

As saídas são `function_name`, `function_arn` e `source_code_hash`. O módulo não cria permissões, filas ou gatilhos. Antes de ativar quaisquer gatilhos futuros, confirme os processadores reais, a desativação da QueueProbe na fila de pagamentos e a situação do runtime dotnet8.

## Validar sem backend

Execute na raiz de FCG.NotificationsAPI com Terraform 1.11 ou superior da série 1.x. A inicialização requer o provider hashicorp/aws compatível com ~> 6.75.0 em cache ou acesso ao registry.

```powershell
$module = 'terraform/modules/notifications-lambda'
$check = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $check | Out-Null
Copy-Item -Path "$module/*.tf" -Destination $check
terraform "-chdir=$check" fmt -check
if ($LASTEXITCODE) { throw 'Falha no fmt' }
terraform "-chdir=$check" init -backend=false -input=false
if ($LASTEXITCODE) { throw 'Falha no init' }
terraform "-chdir=$check" validate
if ($LASTEXITCODE) { throw 'Falha no validate' }
```
