using System;
using System.Collections.Generic;
using Archeus.Battle.Presentation.Presenters;

namespace Archeus.Battle.Presentation
{
    public sealed class PresentationRegistry
    {
        private readonly Dictionary<uint, CharacterPresenter> presenters = new();

        public bool Register(CharacterPresenter presenter)
        {
            if (presenter == null)
                return false;
            uint id = presenter.RuntimeID;
            // Destroyed Unity objects compare == null but can remain in C# dictionaries.
            if (presenters.TryGetValue(id, out CharacterPresenter existing))
            {
                if (existing != null)
                    return false;
                presenters.Remove(id);
            }
            return presenters.TryAdd(id, presenter);
        }

        public void Unregister(CharacterPresenter presenter)
        {
            if (ReferenceEquals(presenter, null))
                return;
            Unregister(presenter.RuntimeID, presenter);
        }

        /// <summary>Unregister even a destroyed Unity component, but never another owner's presenter.</summary>
        public void Unregister(uint runtimeID, CharacterPresenter expected)
        {
            if (
                presenters.TryGetValue(runtimeID, out CharacterPresenter existing)
                && ReferenceEquals(existing, expected)
            )
                presenters.Remove(runtimeID);
        }

        public bool TryGet(uint runtimeID, out CharacterPresenter presenter)
        {
            if (!presenters.TryGetValue(runtimeID, out presenter))
                return false;
            if (presenter != null)
                return true;
            presenters.Remove(runtimeID);
            presenter = null;
            return false;
        }

        public void Clear() => presenters.Clear();

        public void ResetAnimations()
        {
            foreach (CharacterPresenter presenter in presenters.Values)
                if (presenter != null && presenter.Animator != null)
                    presenter.Animator.Rebind();
        }
    }
}
