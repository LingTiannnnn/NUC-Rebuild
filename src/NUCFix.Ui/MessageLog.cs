using System;
using System.Collections.Generic;

namespace NUCFix.Ui
{
    internal sealed class UiMessage
    {
        public readonly DateTime AtLocal;
        public readonly StatusLevel Level;
        public readonly string Text;

        public UiMessage(DateTime atLocal, StatusLevel level, string text)
        {
            AtLocal = atLocal;
            Level = level;
            Text = text;
        }
    }

    internal sealed class MessageLog
    {
        public const int Capacity = 100;

        private readonly List<UiMessage> _items = new List<UiMessage>();

        public event Action Changed;

        public int Count
        {
            get { return _items.Count; }
        }

        public UiMessage Latest
        {
            get { return _items.Count == 0 ? null : _items[_items.Count - 1]; }
        }

        public void Add(StatusLevel level, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _items.Add(new UiMessage(DateTime.Now, level, text));
            if (_items.Count > Capacity) _items.RemoveAt(0);

            Action handler = Changed;
            if (handler != null) handler();
        }

        public UiMessage[] Recent()
        {
            UiMessage[] copy = new UiMessage[_items.Count];
            for (int i = 0; i < _items.Count; i++)
            {
                copy[i] = _items[_items.Count - 1 - i];
            }
            return copy;
        }
    }
}
