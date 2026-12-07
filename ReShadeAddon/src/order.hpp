#pragma once
#include <algorithm>
#include <cstddef>

namespace wrp {
// Moves `first` to the front and `last` to the back, keeping everything else in its
// relative order. A zero or absent handle is left alone. Returns true if anything moved.
template <typename T> bool place_ends(T *order, size_t count, T first, T last) {
    if (order == nullptr || count == 0) return false;
    bool moved = false;
    T *const end = order + count;
    if (!(first == T {})) {
        T *const it = std::find(order, end, first);
        if (it != end && it != order) { std::rotate(order, it, it + 1); moved = true; }
    }
    if (!(last == T {})) {
        T *const it = std::find(order, end, last);
        if (it != end && it != end - 1) { std::rotate(it, it + 1, end); moved = true; }
    }
    return moved;
}
}
