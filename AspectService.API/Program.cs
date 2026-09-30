using System.Reflection;
using System.Text.Json.Serialization;
using AspectService.API.Services;
using AspectService.Infrastructure;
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

// Хранилище двойников, история и настройки в JSON-файлах, адаптеры MQTT и Modbus TCP, встроенный брокер и симуляторы двигателей.
builder.Services.AddAspectInfrastructure(builder.Configuration);
builder.Services.AddSingleton<TwinService>();

// Порядок важен: история восстанавливается до начала приёма измерений.
builder.Services.AddHostedService<TwinHistoryService>();
builder.Services.AddHostedService<TwinIngestionService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();

// Нужен тестам API (WebApplicationFactory<Program>).
public partial class Program;
