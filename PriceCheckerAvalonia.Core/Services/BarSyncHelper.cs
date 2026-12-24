using System;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using Npgsql;
using PriceCheckerAvalonia.Core.Model;
using System.Collections.Generic;

namespace PriceCheckerAvalonia.Core.Services
{
    public static class BarSyncHelper
    {
        // Fetch one row per barcode (from the latest effective price list) and replace local t_bar
        public static async Task<int> FetchAndUpsertBarsAsync(LocalDatabase localDb)
        {
            if (localDb == null) throw new ArgumentNullException(nameof(localDb));

            var masterIp = localDb.GetSetting("master_ip");
            if (string.IsNullOrEmpty(masterIp))
                return 0;

            var barConnStr = $"Host={masterIp};Port=5432;Database=iris-db;Username=dba;Password=dba;Pooling=true;";

            await using var conn = new NpgsqlConnection(barConnStr);
            await conn.OpenAsync();

            var bars = (await conn.QueryAsync<t_bar>(@"
                SELECT DISTINCT ON (t_bar.bar)
                    t_bar.id_bar,
                    t_bar.id_article,
                    t_bar.id_measure,
                    t_bar.bar,
                    t_bar.dtype,
                    t_bar.memo,
                    t_price.price
                FROM public.t_bar
                JOIN public.t_price
                    ON t_price.id_bar = t_bar.id_bar
                JOIN public.t_price_list
                    ON t_price_list.id_price_list = t_price.id_price_list
                WHERE t_price_list.fromdate <= extract(epoch from now())
                ORDER BY t_bar.bar, t_price_list.fromdate DESC, t_price.id_price_list DESC
            ")).ToList();

            // Магазин змінили під час завантаження
            if (localDb.GetSetting("master_ip") != masterIp)
                return 0;

            if (bars.Any())
            {
                localDb.ReplaceBars(bars);
            }

            return bars.Count;
        }
    }
}
