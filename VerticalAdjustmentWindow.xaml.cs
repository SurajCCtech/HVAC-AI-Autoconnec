using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace HVACAutoConnect
{
    // Window that allows users to visually adjust vertical (Z) positions of placed
    // HVAC components before finalizing placement. Supports applying an offset and
    // saving or canceling the changes.
    public partial class VerticalAdjustmentWindow : Window
    {
        private readonly Document _doc;
        private readonly List<FamilyInstance> _components;
        private readonly Dictionary<ElementId, XYZ> _originalLocations;
        private double _currentOffset = 0;

        public bool IsSaved { get; private set; } = false;

        public VerticalAdjustmentWindow(Document doc, List<FamilyInstance> components)
        {
            InitializeComponent();

            _doc = doc;
            _components = components;
            _originalLocations = new Dictionary<ElementId, XYZ>();

            // Store original locations
            foreach (var component in _components)
            {
                LocationPoint locPoint = component.Location as LocationPoint;
                if (locPoint != null)
                {
                    _originalLocations[component.Id] = locPoint.Point;
                }
            }

            UpdateEquipmentSummary();
        }

        // Update the UI summary of how many components of each type are present.
        private void UpdateEquipmentSummary()
        {
            int supplyDiffusers = 0;
            int returnDiffusers = 0;
            int vavUnits = 0;

            foreach (var component in _components)
            {
                string familyName = component.Symbol.FamilyName.ToLower();
                if (familyName.Contains("supply"))
                    supplyDiffusers++;
                else if (familyName.Contains("return"))
                    returnDiffusers++;
                else if (familyName.Contains("vav"))
                    vavUnits++;
            }

            EquipmentSummary.Text = $"Supply Diffusers: {supplyDiffusers}\n" +
                                   $"Return Diffusers: {returnDiffusers}\n" +
                                   $"VAV Units: {vavUnits}\n" +
                                   $"Total: {_components.Count}";
        }

        private void ZOffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ZOffsetValue != null)
            {
                ZOffsetValue.Text = $"{e.NewValue:F1} ft";
            }
        }

        // Apply the Z offset to all components directly in the Revit document inside a Transaction.
        private void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                double newOffset = ZOffsetSlider.Value;

                // Disable button while processing
                ApplyButton.IsEnabled = false;
                StatusText.Text = "Moving components...";
                StatusText.Foreground = System.Windows.Media.Brushes.Blue;

                // Force UI update
                this.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() => { }));

                // Move components directly
                using (Transaction trans = new Transaction(_doc, "Adjust Vertical Position"))
                {
                    trans.Start();

                    foreach (var component in _components)
                    {
                        if (_originalLocations.TryGetValue(component.Id, out XYZ originalLocation))
                        {
                            LocationPoint locPoint = component.Location as LocationPoint;
                            if (locPoint != null)
                            {
                                XYZ newLocation = new XYZ(
                                    originalLocation.X,
                                    originalLocation.Y,
                                    originalLocation.Z + newOffset);

                                locPoint.Point = newLocation;
                            }
                        }
                    }

                    trans.Commit();

                    // Regenerate within transaction
                    try
                    {
                        _doc.Regenerate();
                    }
                    catch
                    {
                        // Regenerate might fail in some contexts, ignore if so
                    }
                }

                _currentOffset = newOffset;

                StatusText.Text = $"Applied offset of {newOffset:F1} ft. You can adjust again or click Save to continue.";
                StatusText.Foreground = System.Windows.Media.Brushes.Green;
                SaveButton.IsEnabled = true;
                ApplyButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Error: {ex.Message}";
                StatusText.Foreground = System.Windows.Media.Brushes.Red;
                ApplyButton.IsEnabled = true;
                SaveButton.IsEnabled = false;
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            IsSaved = true;

            MessageBox.Show(
                $"Vertical positions finalized!\n\n" +
                $"Z-Offset: {_currentOffset:F1} ft\n" +
                $"Components: {_components.Count}\n\n" +
                $"Proceeding to connect components...",
                "Positions Saved",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            this.Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!IsSaved && _currentOffset != 0)
            {
                var result = MessageBox.Show(
                    "Components have been moved but positions not saved.\n\n" +
                    "Close anyway? (You can undo in Revit if needed)",
                    "Unsaved Changes",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (result == MessageBoxResult.No)
                {
                    e.Cancel = true;
                }
            }

            base.OnClosing(e);
        }
    }
}
