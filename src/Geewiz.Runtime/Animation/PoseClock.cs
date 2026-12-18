namespace Geewiz;

/// <summary>Stagger distant pose work. A change to a faster tier samples immediately.</summary>
internal struct PoseClock
{
    float _age;
    int _tier;
    public bool Due(float elapsed, float squared, float start, bool force, int seed)
    {
        int tier = force || !(start > 0) || squared < start*start ? 1 : squared < 4*start*start ? 2 : 3;
        float interval = tier == 2 ? 1f/30 : 1f/15;
        bool refresh = _tier == 0 || tier <= 1 || tier < _tier;
        if (_tier != tier) _age = (seed & 255) / 256f * interval;
        _tier = tier;
        if (refresh) return true;
        _age += elapsed;
        if (_age + 1e-6f < interval) return false;
        _age = _age < interval ? 0 : _age % interval;
        return true;
    }
}
