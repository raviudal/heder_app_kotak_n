using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FyersDesktopApp
{
    public class ClosedTradeGroup : INotifyPropertyChanged
    {
        private string _groupId;
        private string _name;
        private string _tradeTag;
        private string _exitTime;
        private double _groupPnL;
        private double _groupMargin;
        private string _durationText;
        private double _durationSeconds;
        private ObservableCollection<DraftPosition> _legs;

        public string Group_ID
        {
            get { return _groupId; }
            set { _groupId = value; OnPropertyChanged(); }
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

        public string ExitTime
        {
            get { return _exitTime; }
            set { _exitTime = value; OnPropertyChanged(); }
        }

        public double GroupPnL
        {
            get { return _groupPnL; }
            set 
            { 
                _groupPnL = value; 
                OnPropertyChanged(); 
                OnPropertyChanged("IsGroupPnLPositive");
            }
        }

        public double GroupMargin
        {
            get { return _groupMargin; }
            set { _groupMargin = value; OnPropertyChanged(); }
        }

        public string DurationText
        {
            get { return _durationText; }
            set { _durationText = value; OnPropertyChanged(); }
        }

        public double DurationSeconds
        {
            get { return _durationSeconds; }
            set { _durationSeconds = value; OnPropertyChanged(); }
        }

        public ObservableCollection<DraftPosition> Legs
        {
            get { return _legs; }
            set { _legs = value; OnPropertyChanged(); }
        }

        public bool IsGroupPnLPositive
        {
            get { return GroupPnL >= 0; }
        }

        public ClosedTradeGroup()
        {
            Legs = new ObservableCollection<DraftPosition>();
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
}
