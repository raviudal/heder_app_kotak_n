using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Linq;

namespace FyersDesktopApp
{
    public class DraftTradeGroup : INotifyPropertyChanged
    {
        private string _groupId;
        private string _name;
        private string _tradeTag;
        private double _strategyEntryPrice;
        private double _strategyStopLoss;
        private string _slType;
        private string _strategyTimeframe;
        private string _slExecutionType;
        private double _groupMargin;
        private double _groupMaxProfit;
        private double _groupMaxLoss;
        private double _groupPnL;
        private double _groupPnLPercent;
        private bool _isGroupPnLPositive;
        private ObservableCollection<DraftPosition> _legs;
        private int _dte;
        private string _groupBreakeven;
        private bool _isSlHit;
        private string _strategyNote;
        private string _strategyTags;
        private bool _isNotesTagsVisible;

        public string Group_ID
        {
            get { return _groupId; }
            set { _groupId = value; OnPropertyChanged(); }
        }

        public bool IsNotesTagsVisible
        {
            get { return _isNotesTagsVisible; }
            set { _isNotesTagsVisible = value; OnPropertyChanged(); }
        }

        public string StrategyNote
        {
            get { return _strategyNote; }
            set { _strategyNote = value; OnPropertyChanged(); }
        }

        public string StrategyTags
        {
            get { return _strategyTags; }
            set 
            { 
                _strategyTags = value; 
                OnPropertyChanged(); 
                OnPropertyChanged("AttachedTagsList"); 
            }
        }

        private static readonly string[][] AlternateColors = new[]
        {
            new[] { "#0D47A1", "#1E88E5", "#E3F2FD" }, // Blue
            new[] { "#004D40", "#00897B", "#E0F2F1" }, // Teal
            new[] { "#4A148C", "#8E24AA", "#F3E5F5" }, // Purple
            new[] { "#E65100", "#FB8C00", "#FFF3E0" }, // Amber
            new[] { "#B71C1C", "#E53935", "#FFEBEE" }, // Red
            new[] { "#1A237E", "#3949AB", "#E8EAF6" }  // Indigo
        };

        public System.Collections.Generic.List<TagItem> AttachedTagsList
        {
            get
            {
                if (string.IsNullOrEmpty(_strategyTags)) return new System.Collections.Generic.List<TagItem>();
                var tags = _strategyTags.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                                       .Select(t => t.Trim())
                                       .Where(t => !string.IsNullOrEmpty(t))
                                       .ToList();

                var list = new System.Collections.Generic.List<TagItem>();
                for (int i = 0; i < tags.Count; i++)
                {
                    var colorScheme = AlternateColors[i % AlternateColors.Length];
                    list.Add(new TagItem
                    {
                        Name = tags[i],
                        BackgroundColor = colorScheme[0],
                        BorderColor = colorScheme[1],
                        ForegroundColor = colorScheme[2],
                        Group_ID = this.Group_ID
                    });
                }
                return list;
            }
        }

        public bool IsSlHit
        {
            get { return _isSlHit; }
            set { _isSlHit = value; OnPropertyChanged(); }
        }

        public string GroupBreakeven
        {
            get { return _groupBreakeven; }
            set { _groupBreakeven = value; OnPropertyChanged(); }
        }

        public string Name
        {
            get { return _name; }
            set { _name = value; OnPropertyChanged(); }
        }

        public string Trade_Tag
        {
            get { return _tradeTag; }
            set { _tradeTag = value; OnPropertyChanged(); }
        }

        public int Dte
        {
            get { return _dte; }
            set { _dte = value; OnPropertyChanged(); }
        }

        public double StrategyEntryPrice
        {
            get { return _strategyEntryPrice; }
            set { _strategyEntryPrice = value; OnPropertyChanged(); }
        }

        public double StrategyStopLoss
        {
            get { return _strategyStopLoss; }
            set { _strategyStopLoss = value; OnPropertyChanged(); }
        }

        public string SlType
        {
            get { return _slType; }
            set { _slType = value; OnPropertyChanged(); }
        }

        public string StrategyTimeframe
        {
            get { return _strategyTimeframe; }
            set { _strategyTimeframe = value; OnPropertyChanged(); }
        }

        public string SlExecutionType
        {
            get { return _slExecutionType; }
            set { _slExecutionType = value; OnPropertyChanged(); }
        }

        public double GroupMargin
        {
            get { return _groupMargin; }
            set { _groupMargin = value; OnPropertyChanged(); }
        }

        public double GroupMaxProfit
        {
            get { return _groupMaxProfit; }
            set { _groupMaxProfit = value; OnPropertyChanged(); }
        }

        public double GroupMaxLoss
        {
            get { return _groupMaxLoss; }
            set { _groupMaxLoss = value; OnPropertyChanged(); }
        }

        public double GroupPnL
        {
            get { return _groupPnL; }
            set 
            { 
                _groupPnL = value; 
                OnPropertyChanged(); 
                IsGroupPnLPositive = _groupPnL >= 0;
                RecalculatePercent();
            }
        }

        public double GroupPnLPercent
        {
            get { return _groupPnLPercent; }
            set { _groupPnLPercent = value; OnPropertyChanged(); }
        }

        public bool IsGroupPnLPositive
        {
            get { return _isGroupPnLPositive; }
            set { _isGroupPnLPositive = value; OnPropertyChanged(); }
        }

        public ObservableCollection<DraftPosition> Legs
        {
            get { return _legs; }
            set { _legs = value; OnPropertyChanged(); }
        }

        public DraftTradeGroup()
        {
            Legs = new ObservableCollection<DraftPosition>();
        }

        public void RecalculatePercent()
        {
            if (GroupMargin > 0)
            {
                GroupPnLPercent = Math.Round((GroupPnL / GroupMargin) * 100, 2);
            }
            else
            {
                GroupPnLPercent = 0;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
        {
            var handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(name));
            }
        }
    }

    public class TagItem
    {
        public string Name { get; set; }
        public string BackgroundColor { get; set; }
        public string BorderColor { get; set; }
        public string ForegroundColor { get; set; }
        public string Group_ID { get; set; }
    }
}
