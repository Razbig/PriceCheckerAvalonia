using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Linq;
using System;
using Avalonia.Threading;
using PriceCheckerAvalonia.Core.Model;
using PriceCheckerAvalonia.Core.Services;

namespace PriceCheckerAvalonia.ViewModels
{
    public class SettingsViewModel : INotifyPropertyChanged
    {
        private readonly LocalDatabase? _localDb;
        public ObservableCollection<Store> Stores { get; } = new();

        private bool _isPrint32 = true;
        public bool IsPrint32
        {
            get => _isPrint32;
            set
            {
                if (_isPrint32 == value) return;
                _isPrint32 = value;
                // persist
                if (_localDb != null)
                    _localDb.SetPrintTypeDefault(value ? "32" : "39");
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsPrint39));
            }
        }

        public bool IsPrint39
        {
            get => !_isPrint32;
            set
            {
                IsPrint32 = !value;
            }
        }

        private Store? _selectedStore;
        private bool _suppressSelectionSave;
        public Store? SelectedStore
        {
            get => _selectedStore;
            set
            {
                if (_selectedStore == value) return;
                _selectedStore = value;
                if (!_suppressSelectionSave && value != null && _localDb != null)
                {
                    try
                    {
                        _localDb.SetShop(value.ShopId, value.ShopName);
                    }
                    catch (Microsoft.Data.Sqlite.SqliteException)
                    {
                        // База може тимчасово бути зайнята фоновою синхронізацією.
                        // Завдання зміни магазину не має аварійно закривати налаштування.
                    }
                }
                OnPropertyChanged();
            }
        }

        public SettingsViewModel(LocalDatabase? localDb)
        {
            _localDb = localDb;
        }

        public async Task InitializeAsync()
        {
            if (_localDb == null)
                return;

            var data = await Task.Run(() =>
            {
                var stores = _localDb.GetStores();
                var printType = "32";
                var shopId = 0;
                var shopName = string.Empty;
                try
                {
                    printType = _localDb.GetPrintTypeDefault();
                    shopId = _localDb.GetShopId();
                    shopName = _localDb.GetShopName();
                }
                catch
                {
                    // Temporary database locking must not block the settings screen.
                }
                return (stores, printType, shopId, shopName);
            });

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _suppressSelectionSave = true;
                _isPrint32 = data.printType == "32";
                OnPropertyChanged(nameof(IsPrint32));
                OnPropertyChanged(nameof(IsPrint39));

                Stores.Clear();
                foreach (var store in data.stores)
                    Stores.Add(store);

                if (data.shopId != 0)
                {
                    var selected = Stores.FirstOrDefault(x => x.ShopId == data.shopId);
                    if (selected == null)
                    {
                        selected = new Store { ShopId = data.shopId, ShopName = data.shopName };
                        Stores.Add(selected);
                    }
                    SelectedStore = selected;
                }
                _suppressSelectionSave = false;
            });

            await LoadStoresFromRemoteAsync();
        }

        public async Task LoadStoresFromRemoteAsync()
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                var resp = await http.GetAsync("https://pim.almi.odesa.ua/PIMOpen/hs/mobile/stores");
                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadAsStringAsync();

                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                List<Store> stores = new();
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Array)
                    {
                        stores = JsonSerializer.Deserialize<List<Store>>(root.GetRawText(), options) ?? new List<Store>();
                    }
                    else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("shops", out var shopsProp) && shopsProp.ValueKind == JsonValueKind.Array)
                    {
                        stores = JsonSerializer.Deserialize<List<Store>>(shopsProp.GetRawText(), options) ?? new List<Store>();
                    }
                    else
                    {
                        // Fallback: try to deserialize root as list
                        stores = JsonSerializer.Deserialize<List<Store>>(json, options) ?? new List<Store>();
                    }
                }
                catch
                {
                    stores = new List<Store>();
                }

                if (_localDb != null)
                {
                    var updatedStores = await Task.Run(() =>
                    {
                        _localDb.UpsertStores(stores);
                        return (_localDb.GetStores(), _localDb.GetShopId());
                    });

                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        _suppressSelectionSave = true;
                        Stores.Clear();
                        foreach (var store in updatedStores.Item1)
                            Stores.Add(store);
                        if (updatedStores.Item2 != 0)
                            SelectedStore = Stores.FirstOrDefault(x => x.ShopId == updatedStores.Item2);
                        _suppressSelectionSave = false;
                    });
                }
            }
            catch
            {
                // ignore network errors for now
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
