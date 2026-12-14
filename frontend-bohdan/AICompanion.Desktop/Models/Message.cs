using CommunityToolkit.Mvvm.ComponentModel;
using System;


namespace AICompanion.Desktop.Models
{
    public partial class Message : ObservableObject
    {
        [ObservableProperty]
        private string text = string.Empty;

        [ObservableProperty]
        private string sender = string.Empty;

        [ObservableProperty]
        private DateTime time = DateTime.Now;
    }
}
