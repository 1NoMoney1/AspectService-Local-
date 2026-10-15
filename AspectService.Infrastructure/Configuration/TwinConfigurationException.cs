namespace AspectService.Infrastructure.Configuration;

/// <summary>Ошибка в файле описания двойника.</summary>
public sealed class TwinConfigurationException : Exception
{
    public TwinConfigurationException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
