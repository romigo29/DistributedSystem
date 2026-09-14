using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Client;

public static class ResponsePrinter
{
    public static void Print(Response response)
    {
        if (response.Success)
        {
            Console.WriteLine("Успешно");
            if (response.Data is not null)
                Console.WriteLine(response.Data.Value.ToString());
        }
        else
        {
            Console.WriteLine($"Ошибка [{response.Error}]: {response.ErrorMessage}");
        }
    }
}
