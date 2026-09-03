using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Client;

/// <summary>
/// Компонент "Response Handler" (см. диаграмму архитектуры, требование 6):
/// отвечает за отображение результата пользователю.
/// </summary>
public static class ResponsePrinter
{
    public static void Print(Response response)
    {
        if (response.Success)
        {
            Console.WriteLine("Успешно.");
            if (response.Data is not null)
                Console.WriteLine(response.Data.Value.ToString());
        }
        else
        {
            // Требование 8: некорректная операция / объект не найден / некорректные данные
            Console.WriteLine($"Ошибка [{response.Error}]: {response.ErrorMessage}");
        }
    }
}
