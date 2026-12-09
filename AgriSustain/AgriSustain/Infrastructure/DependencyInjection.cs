using AgriSustain.Application.Interfaces;
using AgriSustain.Infrastructure.Data;
using AgriSustain.Infrastructure.Repositories;
using AgriSustain.Infrastructure.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSustain.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services,
        string connectionString)
    {
        services.AddDbContext<AgriSustainContext>(options =>
            options.UseSqlServer(connectionString));
        services.AddScoped<IAdministrationRepository, AdministrationRepository>();
        services.AddScoped<IPlatformDashboardRepository, PlatformDashboardRepository>();
        services.AddScoped<ISubscriptionTierRepository, SubscriptionTierRepository>();
        services.AddScoped<IFeeRepository, FeeRepository>();
        services.AddScoped<ICheckoutRepository, CheckoutRepository>();
        services.AddScoped<AgriSustain.Application.Interfaces.Repositories.IOrderAutoCompleteRepository, OrderAutoCompleteRepository>();
        services.AddScoped<IPreOrderRepository, PreOrderRepository>();
        services.AddScoped<IKycVerificationRepository, KycVerificationRepository>();
        services.AddScoped<IOfftakeRepository, OfftakeRepository>();
        services.AddScoped<IOfftakeTerminationRepository, OfftakeRepository>();
        services.AddScoped<AgriSustain.Application.Services.OfftakeTerminationService>();
        services.AddScoped<IUseCaseUnitOfWork, SqlUnitOfWork>();
        services.AddSingleton<IPersistenceErrorClassifier, PersistenceErrorClassifier>();
        return services;
    }
}
