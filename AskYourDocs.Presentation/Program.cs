using AskYourDocs.Presentation.Interfaces;
using AskYourDocs.Presentation.Services;
using AskYourDocs.Presentation.Settings;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ElasticsearchSettings>(builder.Configuration.GetSection("Elasticsearch"));
builder.Services.Configure<OllamaSettings>(builder.Configuration.GetSection("Ollama"));

builder.Services.AddHttpClient("es", (sp, c) => {
    var opts = sp.GetRequiredService<IOptions<ElasticsearchSettings>>().Value;
    c.BaseAddress = new Uri(opts.BaseUrl);
});
builder.Services.AddHttpClient("ollama", (sp, c) => {
    var opts = sp.GetRequiredService<IOptions<OllamaSettings>>().Value;
    c.BaseAddress = new Uri(opts.BaseUrl);
});

builder.Services.AddSingleton<ITextChunker, TextChunker>();
builder.Services.AddScoped<IIngestService, IngestService>();
builder.Services.AddScoped<ISearchService, SearchService>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<IESService, ESService>();

builder.Services.AddCors(p => p.AddDefaultPolicy(pol => pol.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddControllers();
builder.Services.AddOpenApi();

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Ask Your Docs AI",
        Version = "v1",
        Description = "API documentation for Ask Your Docs AI application"
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseCors("AllowAllOrigins");
app.UseAuthorization();
app.MapControllers();

app.Run();
