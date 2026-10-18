using UnityEngine.Scripting;

// UnityLinker (IL2CPP, managed stripping) обрабатывает только сборки, на которые ссылается что-то из сборки
// игры. На FrameGen.Runtime не ссылается никто — оверлей и хуки поднимаются сами через
// [RuntimeInitializeOnLoadMethod], — и без этого атрибута сборка молча выкидывается из плеера целиком.
[assembly: AlwaysLinkAssembly]
