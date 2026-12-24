using System;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia.Services;

public static class MasterIpService
{
    private const string Url = "https://pim.almi.odesa.ua/RetailHelper/hs/api/shops/getMaster";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    // Повертає true, якщо IP майстра поточного магазину отримано та збережено
    public static async Task<bool> UpdateAsync(PriceCheckerAvalonia.Core.Services.LocalDatabase localDb)
    {
        try
        {
            var shopId = localDb.GetShopId();
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            request.Headers.Authorization = MediaContentService.CreateAuthorization();
            request.Content = new StringContent(
                JsonSerializer.Serialize(new { stock = shopId.ToString() }), Encoding.UTF8, "application/json");

            using var response = await Http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            if (!document.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("master_ip", out var ip) ||
                string.IsNullOrEmpty(ip.GetString()) ||
                localDb.GetShopId() != shopId)
                return false;

            localDb.SetSetting("master_ip", ip.GetString()!);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MasterIp] {ex.Message}");
            return false;
        }
    }
}
