using UnityEngine.Scripting;

// UnityLinker (IL2CPP, managed stripping) only processes assemblies that something in the game's assemblies
// references. Nothing references FrameGen.Runtime (the overlay and hooks start themselves through
// [RuntimeInitializeOnLoadMethod]), so without this attribute the whole assembly is silently stripped from the player.
[assembly: AlwaysLinkAssembly]
