using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace PhoneGallery
{
    internal sealed class AlbumChoice
    {
        public Album Album { get; set; }
        public bool Active { get; set; }
    }

    public partial class AlbumWindow : Window
    {
        readonly Catalog catalog;
        readonly List<AlbumChoice> rows;
        internal AlbumWindow(Catalog data)
        {
            InitializeComponent();
            catalog = data;
            rows = data.Albums.OrderByDescending(a => a.Included).ThenByDescending(a => a.Count)
                .ThenBy(a => a.Path).Select(a => new AlbumChoice { Album=a, Active=a.Included }).ToList();
            List.ItemsSource = rows;
            UpdateSummary();
        }

        void UpdateSummary()
        {
            var selected = rows.Where(r => r.Active).ToList();
            Summary.Text = $"Папок — {selected.Count} з {rows.Count}    ·    Фото — {selected.Sum(r=>r.Album.ImageCount):N0}    ·    Відео — {selected.Sum(r=>r.Album.VideoCount):N0}";
        }

        void SearchFolders(object sender, RoutedEventArgs e)
        {
            if (rows == null) return;
            string query = Find.Text.Trim();
            CollectionViewSource.GetDefaultView(rows).Filter = row =>
                ((AlbumChoice)row).Album.Path.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
        }

        void Choose(object sender, RoutedEventArgs e) => UpdateSummary();
        void Reset(object sender, RoutedEventArgs e)
        {
            foreach (var row in rows) row.Active = row.Album.DefaultIncluded;
            List.Items.Refresh();
            UpdateSummary();
        }

        internal void SaveChoices()
        {
            foreach (var row in rows) row.Album.Included = row.Active;
            catalog.ApplySelection();
        }

        void Apply(object sender, RoutedEventArgs e)
        {
            SaveChoices();
            DialogResult = true;
        }
    }
}
