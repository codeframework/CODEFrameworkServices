using CODE.Framework.Services.Dsl.LanguageServer;

try
{
    return await new Server().RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput());
}
catch (Exception exception) when (exception is IOException or InvalidDataException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"Contract server transport closed ({exception.GetType().Name}).");
    return 1;
}
