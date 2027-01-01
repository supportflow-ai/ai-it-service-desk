using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetArchTest.Rules;
using ServiceDesk.Platform.Persistence;
using ServiceDesk.Modules.AIAssistance;
using ServiceDesk.Modules.AIAssistance.Domain;
using ServiceDesk.Modules.Identity;
using ServiceDesk.Modules.Identity.Application.Auth;
using ServiceDesk.Modules.Knowledge;
using ServiceDesk.Modules.Notifications;
using ServiceDesk.Modules.Ticketing;
using ServiceDesk.Modules.Ticketing.Application.Crud;
using Xunit;
namespace ServiceDesk.ArchitectureTests;

public sealed class BoundaryTests
{
    [Fact]
    public void UseCasesBelongToTheirModuleAndNotToSharedInfrastructure()
    {
        Assert.Same(typeof(TicketingModule).Assembly, typeof(ICreateTicket).Assembly);
        Assert.Same(typeof(IdentityModule).Assembly, typeof(IRegisterUser).Assembly);
        Assert.DoesNotContain(typeof(ApplicationDbContext).Assembly.GetTypes(),
            type => type.Namespace?.StartsWith("ServiceDesk.Modules", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore")] [InlineData("Npgsql")]
    [InlineData("Microsoft.AspNetCore")] [InlineData("ServiceDesk.Platform")]
    public void ApplicationCannotDependOnFrameworkAdapters(string forbidden)
    {
        foreach (var module in ModuleRules.Modules)
            Assert.True(Types.InAssembly(Assembly.Load($"ServiceDesk.Modules.{module}")).That()
                .ResideInNamespace($"ServiceDesk.Modules.{module}.Application")
                .ShouldNot().HaveDependencyOn(forbidden).GetResult().IsSuccessful, $"{module}: {forbidden}");
    }

    [Fact]
    public void EndpointsCannotAccessInfrastructureOrEf()
    {
        foreach (var forbidden in new[] { "ServiceDesk.Platform", "Microsoft.EntityFrameworkCore", "Npgsql" })
        {
            Assert.True(Types.InAssembly(typeof(ServiceDesk.Api.Program).Assembly).That()
                .ResideInNamespace("ServiceDesk.Api.Endpoints").ShouldNot().HaveDependencyOn(forbidden).GetResult().IsSuccessful);
            Assert.True(Types.InAssembly(typeof(ServiceDesk.Api.Program).Assembly).That()
                .ResideInNamespace("ServiceDesk.Api.OpenApi").ShouldNot().HaveDependencyOn(forbidden).GetResult().IsSuccessful);
            foreach (var module in ModuleRules.Modules)
                Assert.True(Types.InAssembly(Assembly.Load($"ServiceDesk.Modules.{module}")).That()
                    .ResideInNamespace($"ServiceDesk.Modules.{module}.Presentation")
                    .ShouldNot().HaveDependencyOn(forbidden).GetResult().IsSuccessful, $"{module}: {forbidden}");
        }
    }

    [Theory]
    [InlineData("Ticketing")] [InlineData("Knowledge")] [InlineData("AIAssistance")] [InlineData("Notifications")]
    public void OnlyIdentityReadsAspNetCoreIdentityTables(string module)
    {
        // Module khác tra người dùng qua IUserDirectory do Identity công bố.
        Assert.True(Types.InAssembly(Assembly.Load($"ServiceDesk.Modules.{module}"))
            .ShouldNot().HaveDependencyOn("Microsoft.AspNetCore.Identity").GetResult().IsSuccessful, module);
    }

    [Fact]
    public void AiDomainCannotAccessTicketEntitiesOrIdentity()
    {
        foreach (var forbidden in new[] { "ServiceDesk.Modules.Ticketing.Domain.Ticket", "ServiceDesk.SharedKernel.Authorization" })
        {
            // AI policies may consume only the published Ticketing value types, never the Ticket aggregate.
            var types = new[] { typeof(AIAnalysis), typeof(AISuggestion), typeof(TriagePolicy) };
            foreach (var type in types)
                Assert.True(Types.InAssembly(type.Assembly).That().HaveName(type.Name).ShouldNot()
                    .HaveDependencyOn(forbidden).GetResult().IsSuccessful);
        }
    }

    [Fact]
    public void WorkerDoesNotReferenceHttpOrApi()
    {
        var worker = Assembly.Load("ServiceDesk.Worker");
        foreach (var forbidden in new[] { "Microsoft.AspNetCore.Http", "ServiceDesk.Api" })
            Assert.True(Types.InAssembly(worker).ShouldNot().HaveDependencyOn(forbidden).GetResult().IsSuccessful);
    }

    /// <summary>
    /// ARCH-15: tác vụ nền trong mã production phải thuộc phạm vi đã duyệt. DEC-05: MVP không tự đóng phiếu.
    /// Thêm tác vụ nền mới cần quyết định nghiệp vụ và cập nhật danh sách này trong cùng PR.
    /// </summary>
    [Fact]
    public void OnlyApprovedBackgroundServicesExist()
    {
        // G4-07 bổ sung worker đối soát; Pha 1 bổ sung worker chỉ mục Knowledge/RAG; auth bổ sung worker email bền vững; APP-12 bổ sung WorkerHeartbeatService; danh sách vẫn đóng với mọi hosted service khác.
        string[] approved = ["AccessTokenRevocationPurgeWorker", "AttachmentReconciliationWorker", "EmailVerificationQueueProcessor", "KnowledgeIndexingWorker", "MfaLoginChallengeCleanupWorker", "NotificationEmailWorker", "PasswordResetQueueProcessor", "ReceiptCleanupWorker", "SlaEvaluationWorker", "WorkerHeartbeatService"];
        var hosted = ModuleRules.Modules.Select(module => Assembly.Load($"ServiceDesk.Modules.{module}"))
            .Append(Assembly.Load("ServiceDesk.Worker"))
            .Append(typeof(ServiceDesk.Api.Program).Assembly)
            .Append(typeof(ApplicationDbContext).Assembly)
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsAbstract && type.GetInterfaces().Any(i => i.FullName == "Microsoft.Extensions.Hosting.IHostedService"))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(approved, hosted);
    }

    [Fact]
    public void ApiHostDoesNotRegisterModuleBackgroundServices()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SecretKey"] = "architecture_test_signing_key_0123456789abcdef",
                ["Otp:Key"] = Convert.ToBase64String(new byte[32])
            })
            .Build();
        var services = new ServiceCollection();
        services.AddIdentityModule(configuration);
        services.AddTicketingModule();
        services.AddKnowledgeModule();
        services.AddNotificationsModule();
        services.AddAIAssistanceModule(configuration);

        var moduleHostedServices = services
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Where(d => d.ImplementationType?.Assembly.GetName().Name?.StartsWith("ServiceDesk.Modules.", StringComparison.Ordinal) == true)
            .Select(d => d.ImplementationType!.FullName)
            .ToArray();

        Assert.Empty(moduleHostedServices);
    }
}
