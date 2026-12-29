// SPDX-FileCopyrightText: 2026 Geovanni Lima
// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaRelay;

// Included only in the isolated clean source kit. No setting or command-line override.
internal static class CleanEdition
{
    internal static bool ImageLabs => false;

    internal static void RequireImageLabs()
    {
        if (!ImageLabs)
            throw new NotSupportedException("Image Labs are unavailable in this edition.");
    }
}
