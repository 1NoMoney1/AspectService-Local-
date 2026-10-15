using System.Reflection;
using System.Text.Json.Serialization;
using AspectService.API.Distributed;
using AspectService.API.Services;
using AspectService.Infrastructure.Distributed;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "AspectService",
        Version = "v1",
        Description = "Цифровой двойник насосной станции на базе параметрической и квалиметрической моделей.",
    });
    options.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml"));
});

// Состав процесса зависит от роли (Node:Role): монолит со всеми частями или одна часть
// распределённой системы - узел двойников, архив истории, API-шлюз и т. д.
var role = builder.AddNodeRole();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseExceptionHandler();

if (app.Environment.IsDevelopment() && role.HasTwinApi())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Узлы распределённой системы обращаются друг к другу по HTTP внутри своей сети.
if (role == NodeRole.Monolith)
    app.UseHttpsRedirection();

app.UseAuthorization();

app.MapNodeRole(role);

app.Run();

// Нужен тестам API (WebApplicationFactory<Program>).
public partial class Program;
