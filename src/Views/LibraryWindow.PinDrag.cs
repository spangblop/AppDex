using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private sealed class PinDragLayout
        {
            internal readonly Button[] Cards;
            internal readonly Rect[] Slots;
            internal readonly int SourceIndex;
            internal readonly bool Horizontal;
            internal int? PreviewSlot;

            internal PinDragLayout(Button[] cards, string id, bool horizontal)
            {
                Cards = cards;
                Slots = cards.Select(card => new Rect(LayoutInformation.GetLayoutSlot(card).TopLeft, card.RenderSize)).ToArray();
                SourceIndex = Array.FindIndex(cards, card => ((Game)card.DataContext).Id == id);
                Horizontal = horizontal;
            }

            internal double SlotStart(int index)
            {
                if (index < Slots.Length) return Horizontal ? Slots[index].Left : Slots[index].Top;
                if (Slots.Length == 0) return 2;
                var last = Slots[Slots.Length - 1];
                var margin = Cards[Cards.Length - 1].Margin;
                return Horizontal ? last.Right + margin.Right : last.Bottom + margin.Bottom;
            }

            internal double Boundary(int index, int remaining)
            {
                var card = Slots[index];
                double top = PreviewSlot.HasValue
                    ? SlotStart(remaining < PreviewSlot.Value ? remaining : remaining + 1) : Horizontal ? card.Left : card.Top;
                return top + (Horizontal ? card.Width : card.Height) / 2;
            }
        }

        private static DropPosition FindPinDestination(PinDragLayout pins, double y)
        {
            int slot = 0;
            for (int index = 0; index < pins.Slots.Length; index++)
            {
                if (index == pins.SourceIndex) continue;
                // Use the preview order after the first hover, so the gap stays put under the pointer.
                if (y < pins.Boundary(index, slot))
                    return new DropPosition { Kind = DropKind.Pin, Slot = slot, Label = "Pin before " + TileName(pins.Cards[index]) };
                slot++;
            }
            return new DropPosition { Kind = DropKind.Pin, Slot = slot, Label = slot == 0 ? "Pin at the start" : "Pin at the end" };
        }

        private void ProjectPins(PinDragLayout pins, int? slot, bool animate)
        {
            int? previousSlot = pins.PreviewSlot;
            if (previousSlot == slot) return;
            pins.PreviewSlot = slot;
            double extent = slot.HasValue && pins.SourceIndex < 0
                ? pins.SlotStart(pins.Slots.Length) + (pins.Horizontal ? 43 : PinnedTileHeight) + 7 : 0;
            Pinned.MinWidth = pins.Horizontal ? extent : 0;
            Pinned.MinHeight = pins.Horizontal ? 0 : extent;
            int remaining = 0;
            for (int index = 0; index < pins.Cards.Length; index++)
            {
                var button = pins.Cards[index];
                if (index == pins.SourceIndex)
                {
                    button.Opacity = slot.HasValue ? 0 : 1;
                    continue;
                }
                int destination = !slot.HasValue ? index : remaining >= slot.Value ? remaining + 1 : remaining;
                int previous = !previousSlot.HasValue ? index : remaining >= previousSlot.Value ? remaining + 1 : remaining;
                remaining++;
                if (previous == destination) continue;
                double offset = pins.SlotStart(destination) - (pins.Horizontal ? pins.Slots[index].Left : pins.Slots[index].Top);
                MoveTile((TranslateTransform)button.RenderTransform, pins.Horizontal ? new Vector(offset, 0) : new Vector(0, offset), animate ? 135 : 0);
            }
        }

        private Rect PinGuide(PinDragLayout pins, int slot, Rect viewport)
        {
            if (pins.Horizontal)
            {
                double x = Pinned.TranslatePoint(new Point(pins.SlotStart(slot) + 2, 0), Page).X;
                x = Math.Max(viewport.Left + 2, Math.Min(x, viewport.Right - 4));
                return new Rect(x, viewport.Top + 3, 2, Math.Max(0, viewport.Height - 6));
            }
            double y = Pinned.TranslatePoint(new Point(0, pins.SlotStart(slot) + 2), Page).Y;
            y = Math.Max(viewport.Top + 2, Math.Min(y, viewport.Bottom - 4));
            return new Rect(viewport.Left + 3, y, Math.Max(0, viewport.Width - 6), 2);
        }

        private void PinFromDrag(string id, int slot)
        {
            int previous = preferences.Pins.IndexOf(id);
            if (previous == slot) return;
            var app = Games.FirstOrDefault(game => game.Id == id);
            if (app == null) return;
            if (previous >= 0)
            {
                preferences.Pins.RemoveAt(previous);
                var button = Pinned.Children[previous];
                Pinned.Children.RemoveAt(previous);
                Pinned.Children.Insert(slot, button);
            }
            preferences.Pins.Insert(slot, id);
            if (previous < 0) RenderPins(Games.ToDictionary(game => game.Id));
            QueuePreferences();
            LibraryChanged?.Invoke();
            Announce(previous < 0 ? "Pinned " + app.Name + "." : "Moved " + app.Name + " in Pinned.");
            PlayUiSound(UiCue.Drop);
        }
    }
}
