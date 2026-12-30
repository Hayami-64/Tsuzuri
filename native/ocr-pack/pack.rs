/// Pack 48 contiguous rows of BGR8 into zero-padded B, G, R float planes.
/// Returns 0 on success or -1 for invalid dimensions, lengths or pointers.
///
/// # Safety
/// The caller must keep disjoint buffers alive for the entire call. `src` must
/// be readable for `bytes` bytes and `dst` exclusively writable for `floats`
/// aligned f32 elements.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn pack_v1(
    src: *const u8,
    bytes: usize,
    dst: *mut f32,
    floats: usize,
    width: usize,
    pitch: usize,
) -> i32 {
    const HEIGHT: usize = 48;
    if src.is_null()
        || dst.is_null()
        || !dst.is_aligned()
        || !(18..=3200).contains(&width)
        || !matches!(pitch, 1152 | 2048 | 3200)
        || width > pitch
        || bytes != HEIGHT * width * 3
        || floats != HEIGHT * pitch * 3
    {
        return -1;
    }

    let input = unsafe { std::slice::from_raw_parts(src, bytes) };
    let output = unsafe { std::slice::from_raw_parts_mut(dst, floats) };
    let (blue, rest) = output.split_at_mut(HEIGHT * pitch);
    let (green, red) = rest.split_at_mut(HEIGHT * pitch);
    for y in 0..HEIGHT {
        let line = &input[y * width * 3..(y + 1) * width * 3];
        let range = y * pitch..(y + 1) * pitch;
        let b = &mut blue[range.clone()];
        let g = &mut green[range.clone()];
        let r = &mut red[range];
        for x in 0..width {
            b[x] = line[3 * x] as f32 / 127.5 - 1.0;
            g[x] = line[3 * x + 1] as f32 / 127.5 - 1.0;
            r[x] = line[3 * x + 2] as f32 / 127.5 - 1.0;
        }
        b[width..].fill(0.0);
        g[width..].fill(0.0);
        r[width..].fill(0.0);
    }
    0
}

// Counts are bounded by the frame and detector limits before this check.
fn valid_buffers<T, U>(src: *const T, input: usize, dst: *mut U, output: usize) -> bool {
    if src.is_null() || dst.is_null() || !src.is_aligned() || !dst.is_aligned() {
        return false;
    }
    let Some(src_end) = src.addr().checked_add(input * size_of::<T>()) else {
        return false;
    };
    let Some(dst_end) = dst.addr().checked_add(output * size_of::<U>()) else {
        return false;
    };
    src_end <= dst.addr() || dst_end <= src.addr()
}

/// Copy a rectangle from a tightly packed BGRA frame into an exact-sized buffer.
///
/// # Safety
/// The caller must keep the source readable and the destination exclusively
/// writable for the duration of the call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn crop_bgra_v1(
    src: *const u8,
    src_len: usize,
    src_width: usize,
    src_height: usize,
    x: usize,
    y: usize,
    w: usize,
    h: usize,
    dst: *mut u8,
    dst_len: usize,
) -> i32 {
    const MAX_SIDE: usize = 16_384;
    if !(1..=MAX_SIDE).contains(&src_width)
        || !(1..=MAX_SIDE).contains(&src_height)
        || !(1..=src_width).contains(&w)
        || !(1..=src_height).contains(&h)
        || x > src_width - w
        || y > src_height - h
    {
        return -1;
    }
    let stride = src_width * 4;
    let frame_bytes = stride * src_height;
    let row_bytes = w * 4;
    if src_len < frame_bytes
        || dst_len != row_bytes * h
        || !valid_buffers(src, frame_bytes, dst, dst_len)
    {
        return -1;
    }
    for row in 0..h {
        let offset = (y + row) * stride + x * 4;
        unsafe {
            std::ptr::copy_nonoverlapping(src.add(offset), dst.add(row * row_bytes), row_bytes);
        }
    }
    0
}

// GpuDetector resizes each side to at most 1280 pixels.
const MAX_DETECTOR_PLANE: usize = 1280 * 1280;

/// Normalize interleaved BGR8 into the detector's three contiguous float planes.
///
/// # Safety
/// `src` must be readable for `bytes` bytes and `dst` exclusively writable for
/// `floats` aligned f32 elements throughout the call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn detector_input_v1(
    src: *const u8,
    bytes: usize,
    dst: *mut f32,
    floats: usize,
) -> i32 {
    let plane = bytes / 3;
    if !(1..=MAX_DETECTOR_PLANE).contains(&plane)
        || bytes != 3 * plane
        || floats != bytes
        || !valid_buffers(src, bytes, dst, floats)
    {
        return -1;
    }
    let input = unsafe { std::slice::from_raw_parts(src, bytes) };
    let output = unsafe {
        std::slice::from_raw_parts_mut(dst.cast::<std::mem::MaybeUninit<f32>>(), floats)
    };
    let (blue, rest) = output.split_at_mut(plane);
    let (green, red) = rest.split_at_mut(plane);
    for (i, px) in input.chunks_exact(3).enumerate() {
        blue[i].write((px[0] as f32 / 255.0 - 0.485) / 0.229);
        green[i].write((px[1] as f32 / 255.0 - 0.456) / 0.224);
        red[i].write((px[2] as f32 / 255.0 - 0.406) / 0.225);
    }
    0
}

/// Overwrite the entire detector mask, including background pixels on reuse.
///
/// # Safety
/// `scores` must be readable for `plane` aligned f32 elements and `dst`
/// exclusively writable for `bytes` bytes throughout the call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn detector_mask_v1(
    scores: *const f32,
    plane: usize,
    dst: *mut u8,
    bytes: usize,
) -> i32 {
    if !(1..=MAX_DETECTOR_PLANE).contains(&plane)
        || bytes != plane
        || !valid_buffers(scores, plane, dst, bytes)
    {
        return -1;
    }
    let input = unsafe { std::slice::from_raw_parts(scores, plane) };
    for (i, &score) in input.iter().enumerate() {
        unsafe { dst.add(i).write(if score > 0.20 { 255 } else { 0 }) };
    }
    0
}
