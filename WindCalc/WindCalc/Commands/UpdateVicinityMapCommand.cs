using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using WindCalc.Engine;

namespace WindCalc.Commands
{
    /// <summary>
    /// Reads the Project Address from Project Information, downloads a Google road map
    /// centered on it (see <see cref="VicinityMapService"/>) and puts it in the
    /// "VICINITY MAP" drafting view at 5.75" wide.
    ///
    /// If the view and image already exist (the CCORPS template ships them on G-001),
    /// the image is reloaded in place, so its viewport, title and sheet position stay put.
    /// Otherwise the view and image are created; place the view on a sheet yourself.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class UpdateVicinityMapCommand : IExternalCommand
    {
        public const string ViewName  = "VICINITY MAP";
        public const string ImageName = "VICINITY MAP";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            const string title = "Update Vicinity Map";
            Document doc = commandData.Application.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show(title, "Open a project first.");
                return Result.Cancelled;
            }

            try
            {
                string address = doc.ProjectInformation?.Address?.Trim() ?? "";
                address = string.Join(", ", address.Split(new[] { '\r', '\n' },
                              StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
                if (address.Length == 0 || address.Contains("["))
                {
                    TaskDialog.Show(title,
                        "Fill in the Project Address in Manage → Project Information first.\n\n" +
                        "Current value: " + (address.Length == 0 ? "(empty)" : address));
                    return Result.Cancelled;
                }

                string key = VicinityMapService.ReadApiKey();
                var geo = VicinityMapService.GeocodeAsync(address, key).GetAwaiter().GetResult();

                string safeTitle = string.Concat(doc.Title.Split(Path.GetInvalidFileNameChars()));
                string png = Path.Combine(VicinityMapService.AppDataFolder, "vicinity",
                                          safeTitle + " - VICINITY MAP.png");
                VicinityMapService.DownloadMapAsync(geo.Lat, geo.Lng, key, png).GetAwaiter().GetResult();

                bool onSheet;
                using (var t = new Transaction(doc, title))
                {
                    t.Start();
                    onSheet = PlaceOrReload(doc, png);
                    t.Commit();
                }

                string precision = geo.LocationType == "ROOFTOP"
                    ? ""
                    : "\n\nNote: Google placed this pin approximately (" + geo.LocationType +
                      "). Check that the pin is on the right lot.";
                TaskDialog.Show(title,
                    "Vicinity map updated.\n\n" + geo.FormattedAddress +
                    "\n" + geo.Lat.ToString("0.000000") + ", " + geo.Lng.ToString("0.000000") +
                    precision +
                    (onSheet ? "" : "\n\nThe VICINITY MAP view is not on a sheet yet — place it on the cover sheet."));
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                TaskDialog.Show(title, ex.Message);
                return Result.Failed;
            }
        }

        /// <summary>Returns true if the VICINITY MAP view is placed on a sheet.</summary>
        private static bool PlaceOrReload(Document doc, string png)
        {
            var opts = new ImageTypeOptions(png, false, ImageTypeSource.Import);

            View view = new FilteredElementCollector(doc).OfClass(typeof(ViewDrafting))
                .Cast<View>().FirstOrDefault(v => !v.IsTemplate && v.Name == ViewName);
            if (view == null)
            {
                var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>().First(t => t.ViewFamily == ViewFamily.Drafting);
                view = ViewDrafting.Create(doc, vft.Id);
                view.Name  = ViewName;
                view.Scale = 1; // image width in the view = printed width
            }

            ImageType type = new FilteredElementCollector(doc).OfClass(typeof(ImageType))
                .Cast<ImageType>().FirstOrDefault(t => t.Name == ImageName);
            if (type == null)
            {
                type = ImageType.Create(doc, opts);
                try { type.Name = ImageName; } catch { /* name clash: keep Revit's name */ }
            }
            else
            {
                type.ReloadFrom(opts);
            }

            ImageInstance inst = new FilteredElementCollector(doc, view.Id).OfClass(typeof(ImageInstance))
                .Cast<ImageInstance>().FirstOrDefault(i => i.GetTypeId() == type.Id);
            if (inst == null)
            {
                inst = ImageInstance.Create(doc, view, type.Id,
                    new ImagePlacementOptions(XYZ.Zero, BoxPlacement.Center));
            }

            double printWidthFt = VicinityMapService.PrintWidthInches / 12.0;
            inst.Width = printWidthFt * view.Scale;

            return new FilteredElementCollector(doc).OfClass(typeof(Viewport))
                .Cast<Viewport>().Any(vp => vp.ViewId == view.Id);
        }
    }
}
