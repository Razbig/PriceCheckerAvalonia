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
        private bool _isInitialized;
        private string _originalPrintType = "32";
        private int _originalShopId;
        private bool _originalSnowfallEnabled = true;
        private bool _isSnowfallEnabled = true;

        public bool HasChanges => _isInitialized &&
            (IsPrint32 != (_originalPrintType == "32") ||
             (SelectedStore?.ShopId ?? 0) != _originalShopId ||
             IsSnowfallEnabled != _originalSnowfallEnabled);

        public bool IsSnowfallEnabled
        {
            get => _isSnowfallEnabled;
            set
            {
                if (_isSnowfallEnabled == value) return;
                _isSnowfallEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SnowfallToggleText));
                OnPropertyChanged(nameof(HasChanges));
            }
        }

        public string SnowfallToggleText => IsSnowfallEnabled
            ? "Вимкнути снігопад"
            : "Увімкнути снігопад";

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
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsPrint39));
                OnPropertyChanged(nameof(HasChanges));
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
        public Store? SelectedStore
        {
            get => _selectedStore;
            set
            {
                if (_selectedStore == value) return;
                _selectedStore = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedStoreDisplayName));
                OnPropertyChanged(nameof(StoreActionText));
                OnPropertyChanged(nameof(HasChanges));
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
                var snowfallEnabled = true;
                try
                {
                    printType = _localDb.GetPrintTypeDefault();
                    shopId = _localDb.GetShopId();
                    shopName = _localDb.GetShopName();
                    snowfallEnabled = !string.Equals(
                        _localDb.GetSetting("snowfall_enabled"),
                        "false",
                        StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    // Temporary database locking must not block the settings screen.
                }
                return (printType, shopId, shopName, snowfallEnabled);
            });

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _isPrint32 = data.printType == "32";
                OnPropertyChanged(nameof(IsPrint32));
                OnPropertyChanged(nameof(IsPrint39));
                _isSnowfallEnabled = data.snowfallEnabled;
                OnPropertyChanged(nameof(IsSnowfallEnabled));
                OnPropertyChanged(nameof(SnowfallToggleText));

                if (data.shopId != 0)
                {
                    var selectedStore = new Store { ShopId = data.shopId, ShopName = data.shopName };
                    Stores.Add(selectedStore);
                    RefreshFilteredStores();
                    SelectedStore = selectedStore;
                }

                _originalPrintType = data.printType;
                _originalShopId = data.shopId;
                _originalSnowfallEnabled = data.snowfallEnabled;
                _isInitialized = true;
                OnPropertyChanged(nameof(HasChanges));
            });
        }

        public void MarkChangesSaved()
        {
            _originalPrintType = IsPrint32 ? "32" : "39";
            _originalShopId = SelectedStore?.ShopId ?? 0;
            _originalSnowfallEnabled = IsSnowfallEnabled;
            OnPropertyChanged(nameof(HasChanges));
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
