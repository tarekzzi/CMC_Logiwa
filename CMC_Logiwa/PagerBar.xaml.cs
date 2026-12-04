using System;
using System.Windows;
using System.Windows.Controls;

namespace CMC_Logiwa
{
    /// <summary>What one page of a server-side list needs: where it starts, how many rows, and the order (a key the stored procedure knows).</summary>
    public sealed class PageArgs
    {
        public int Offset;
        public int Size = 100;
        public string SortBy;
        public bool Desc;
    }

    /// <summary>
    /// Paging bar for the big lists: the database returns one page at a time (OFFSET / FETCH), so 8,000 orders a day for 30 days still opens at once.
    /// Used with <see cref="ServerSort"/> for sorting by a column header.
    /// </summary>
    public partial class PagerBar : UserControl
    {
        private int _page;          // 0-based
        private int _total;

        /// <summary>Raised when the user picks another page or page size: reload the list (keep the filters and the sort).</summary>
        public event EventHandler Changed;

        public PagerBar() { InitializeComponent(); Refresh(); }

        public int PageSize => int.Parse(((ComboBoxItem)cboSize.SelectedItem).Content.ToString());
        public int Page => _page;
        public int Total => _total;
        public int Offset => _page * PageSize;
        public int PageCount => Math.Max(1, (int)Math.Ceiling(_total / (double)PageSize));

        /// <summary>Back to the first page (a filter or the sort changed). Does not raise Changed.</summary>
        public void Reset() { _page = 0; }

        /// <summary>The total number of rows that match the filters (from the last load).</summary>
        public void SetTotal(int total)
        {
            _total = Math.Max(0, total);
            if (_page >= PageCount) _page = PageCount - 1;
            Refresh();
        }

        public PageArgs Args(ServerSort sort) => new PageArgs { Offset = Offset, Size = PageSize, SortBy = sort?.By, Desc = sort?.Desc ?? false };

        private void Refresh()
        {
            int from = _total == 0 ? 0 : Offset + 1;
            int to = Math.Min(_total, Offset + PageSize);
            lblPage.Text = _total == 0 ? "No rows" : $"Rows {from:N0}-{to:N0} of {_total:N0}   ·   Page {_page + 1:N0} of {PageCount:N0}";
            btnFirst.IsEnabled = btnPrev.IsEnabled = _page > 0;
            btnNext.IsEnabled = btnLast.IsEnabled = _page < PageCount - 1;
        }

        private void Go(int page)
        {
            page = Math.Max(0, Math.Min(page, PageCount - 1));
            if (page == _page) return;
            _page = page;
            Refresh();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void First_Click(object sender, RoutedEventArgs e) => Go(0);
        private void Prev_Click(object sender, RoutedEventArgs e) => Go(_page - 1);
        private void Next_Click(object sender, RoutedEventArgs e) => Go(_page + 1);
        private void Last_Click(object sender, RoutedEventArgs e) => Go(PageCount - 1);

        private void Size_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            _page = 0;
            Refresh();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Sorting by a column header, done by the database (the whole list, not only the page on screen). Give each sortable column a
    /// SortMemberPath in the XAML = the sort key the stored procedure knows; columns without one are not sortable.
    /// </summary>
    public sealed class ServerSort
    {
        public string By { get; private set; }
        public bool Desc { get; private set; }
        private readonly DataGrid _grid;
        private readonly Action _changed;

        /// <param name="defaultBy">The column the list starts sorted by (shown with its arrow); null = no arrow and the procedure's own default order.</param>
        public ServerSort(DataGrid grid, string defaultBy, bool defaultDesc, Action changed)
        {
            _grid = grid;
            _changed = changed;
            By = defaultBy;
            Desc = defaultDesc;
            grid.Sorting += OnSorting;
            Arrows();
        }

        private void OnSorting(object sender, DataGridSortingEventArgs e)
        {
            e.Handled = true;                                   // the grid must not sort the rows itself: only the page is on screen
            string key = e.Column.SortMemberPath;
            if (string.IsNullOrEmpty(key)) return;
            if (key == By) Desc = !Desc;
            else { By = key; Desc = false; }
            Arrows();
            _changed();
        }

        private void Arrows()
        {
            foreach (var c in _grid.Columns)
                c.SortDirection = c.SortMemberPath == By ? (Desc ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending) : (System.ComponentModel.ListSortDirection?)null;
        }
    }
}
