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
        public ObservableCollection<Store> FilteredStores { get; } = new();
        private bool _isLoadingStores;
        private string _storeSearchText = string.Empty;

        public string StoreSearchText
        {
            get => _storeSearchText;
            set
            {
                if (_storeSearchText == value) return;
                _storeSearchText = value;
                OnPropertyChanged();
                RefreshFilteredStores();
            }
        }

        public string SelectedStoreDisplayName => SelectedStore == null
            ? "Магазин не обрано"
            : $"{SelectedStore.ShopName} (код: {SelectedStore.ShopId})";
        public string StoreActionText => SelectedStore == null ? "Обрати магазин…" : "Змінити…";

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
                OnPropertyChanged(nameof(SelectedStoreDisplayName));
                OnPropertyChanged(nameof(StoreActionText));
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
                return (printType, shopId, shopName);
            });

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _suppressSelectionSave = true;
                _isPrint32 = data.printType == "32";
                OnPropertyChanged(nameof(IsPrint32));
                OnPropertyChanged(nameof(IsPrint39));

                if (data.shopId != 0)
                {
                    var selectedStore = new Store { ShopId = data.shopId, ShopName = data.shopName };
                    Stores.Add(selectedStore);
                    RefreshFilteredStores();
                    SelectedStore = selectedStore;
                }
                _suppressSelectionSave = false;
            });
        }

        public async Task<bool> LoadStoresFromRemoteAsync()
        {
            if (_isLoadingStores)
                return false;

            _isLoadingStores = true;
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

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var selectedStore = SelectedStore;
                    _suppressSelectionSave = true;
                    Stores.Clear();
                    foreach (var store in stores)
                        Stores.Add(store);

                    if (selectedStore != null)
                    {
                        var matchingStore = Stores.FirstOrDefault(x => x.ShopId == selectedStore.ShopId);
                        if (matchingStore == null)
                        {
                            matchingStore = selectedStore;
                            Stores.Add(matchingStore);
                        }
                        SelectedStore = matchingStore;
                    }
                    RefreshFilteredStores();
                    _suppressSelectionSave = false;
                });
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                _isLoadingStores = false;
            }
        }

        private void RefreshFilteredStores()
        {
            FilteredStores.Clear();
            foreach (var store in Stores.Where(store =>
                         string.IsNullOrWhiteSpace(_storeSearchText) ||
                         store.ShopName.Contains(_storeSearchText.Trim(), StringComparison.OrdinalIgnoreCase) ||
                         store.ShopId.ToString().Contains(_storeSearchText.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                FilteredStores.Add(store);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
