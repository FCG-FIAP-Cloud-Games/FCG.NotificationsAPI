using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FCG.Notifications.Lambda.Bootstrap;

internal static class PurchaseNotificationRegistration
{
    // Ativar na composição da Lambda com os adaptadores persistentes do EP02-04.
    internal static IServiceCollection AddPurchaseNotifications(this IServiceCollection services)
    {
        services.TryAddScoped<IPurchaseConfirmationService, PurchaseConfirmationService>();
        services.AddScoped<PurchaseNotificationProcessor>();
        services.AddScoped<Func<PaymentProcessedEvent, Task>>(provider =>
        {
            var processor = provider.GetRequiredService<PurchaseNotificationProcessor>();
            return async payment =>
            {
                var result = await processor.ProcessPaymentAsync(payment, CancellationToken.None);
                if (result.Outcome == PurchaseOutcome.Invalid)
                    throw new InvalidDataException("Pagamento inválido ou conflitante.");
            };
        });
        return services;
    }
}
