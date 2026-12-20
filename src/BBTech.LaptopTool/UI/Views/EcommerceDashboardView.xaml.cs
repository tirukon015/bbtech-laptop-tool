using System;
using System.Windows.Controls;

namespace BBTech.LaptopTool.UI.Views
{
    public partial class EcommerceDashboardView : UserControl
    {
        private readonly MainWindow _shell;

        public EcommerceDashboardView(MainWindow shell)
        {
            InitializeComponent();
            _shell = shell ?? throw new ArgumentNullException(nameof(shell));
            Loaded += (s, e) =>
            {
                DetectViewInstance.HideStartInspection();   // this is already a department's work screen
                DetectViewInstance.StartDetection();
                LoadHandover();
            };
        }

        public DetectView Detect => DetectViewInstance;

        private readonly BBTech.LaptopTool.Services.InspectionManager _mgr = new BBTech.LaptopTool.Services.InspectionManager();

        /// <summary>E-Commerce can send a laptop back to any department too. Nothing is shown when the laptop's records cannot be read.</summary>
        private async void LoadHandover()
        {
            try
            {
                var readiness = await _mgr.InitializeAsync();
                if (_mgr.SaveBlockedReason(readiness) != null) return;
                HandoverPanel panel = null;
                panel = new HandoverPanel(_mgr, BBTech.Core.Testing.Departments.Ecommerce, () => panel.Refresh(_mgr.LatestInspection()));
                panel.BorderThickness = new System.Windows.Thickness(0);
                panel.Refresh(_mgr.LatestInspection());
                HandoverHost.Content = panel;
                HandoverCard.Visibility = panel.Visibility;
            }
            catch (Exception ex) { BBTech.LaptopTool.Logging.AppLog.Warn("Handover panel not shown: " + ex.Message); }
        }
    }
}
