"""MicroLab adapter for the Shine Stacker Python API.

This file contains only workflow glue. Shine Stacker is imported from the user's
selected Python environment and is not copied into this application.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import sys
import time
import traceback


def emit_result(path: Path, data: dict) -> None:
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
    os.replace(temporary, path)


def load_stack(stack_dir: Path) -> tuple[dict, list[Path]]:
    manifest_path = stack_dir / "stack.json"
    if not manifest_path.is_file():
        raise FileNotFoundError(f"Не найден манифест EDF-стека: {manifest_path}")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    width, height, stride = int(manifest["Width"]), int(manifest["Height"]), int(manifest["Stride"])
    fmt = str(manifest["Format"])
    frames = manifest["Frames"]
    if not frames:
        raise ValueError("В исходном EDF-стеке нет кадров.")
    if width <= 0 or height <= 0 or stride <= 0:
        raise ValueError("Размеры/stride в stack.json некорректны.")
    paths = []
    for row in frames:
        name = str(row["FileName"])
        if Path(name).name != name:
            raise ValueError(f"Недопустимое имя файла кадра: {name}")
        path = stack_dir / name
        if not path.is_file():
            raise FileNotFoundError(f"Не найден исходный кадр: {path}")
        paths.append(path)
    return {"width": width, "height": height, "stride": stride, "format": fmt}, paths


def convert_raw_frames(metadata: dict, raw_paths: list[Path], input_dir: Path,
                       progress_callback=None) -> list[Path]:
    import cv2
    import numpy as np

    width, height, stride = metadata["width"], metadata["height"], metadata["stride"]
    fmt = metadata["format"].lower()
    bytes_per_pixel = {"bgr32": 4, "bgr24": 3, "gray8": 1}.get(fmt)
    if bytes_per_pixel is None:
        raise ValueError(f"Формат EDF {metadata['format']} не поддерживается Shine Stacker.")
    if stride < width * bytes_per_pixel:
        raise ValueError("Stride меньше ширины кадра.")

    input_dir.mkdir(parents=True, exist_ok=True)
    converted = []
    for index, raw_path in enumerate(raw_paths, start=1):
        raw = np.fromfile(raw_path, dtype=np.uint8)
        expected = stride * height
        if raw.size != expected:
            raise ValueError(f"{raw_path.name}: ожидалось {expected} байт, получено {raw.size}.")
        rows = raw.reshape(height, stride)
        packed = rows[:, : width * bytes_per_pixel]
        if bytes_per_pixel == 4:
            image = packed.reshape(height, width, 4)[:, :, :3].copy()
        elif bytes_per_pixel == 3:
            image = packed.reshape(height, width, 3).copy()
        else:
            image = packed.reshape(height, width).copy()
        target = input_dir / f"frame_{index:04d}.png"
        if not cv2.imwrite(str(target), image):
            raise OSError(f"Не удалось записать промежуточный PNG: {target}")
        converted.append(target)
        if progress_callback is not None:
            progress_callback(index, len(raw_paths))
        print(f"MicroLab: подготовлен кадр {index}/{len(raw_paths)}", flush=True)
    return converted


def run(stack_dir: Path, work_dir: Path, progress_path: Path) -> dict:
    timings = []
    startup_started = time.perf_counter()
    # Prevent Qt from trying to open a GUI; this is a headless batch worker.
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    from shinestacker.config.app_config import AppConfig
    from shinestacker.algorithms.align import AlignFrames
    from shinestacker.algorithms.pyramid_tiles import PyramidTilesStack
    from shinestacker.algorithms.stack import FocusStack
    from shinestacker.algorithms.stack_framework import CombinedActions, StackJob

    import cv2
    timings.append({"Stage": "Инициализация Shine Stacker и библиотек", "DurationMilliseconds":
                    (time.perf_counter() - startup_started) * 1000.0})

    load_started = time.perf_counter()
    metadata, raw_paths = load_stack(stack_dir)
    work_dir.mkdir(parents=True, exist_ok=True)
    timings.append({"Stage": "Чтение манифеста EDF", "DurationMilliseconds":
                    (time.perf_counter() - load_started) * 1000.0})
    progress_state = {"percent": 0, "task": "", "phase": "Подготовка кадров",
                      "current": 0, "total": max(1, len(raw_paths)), "base": 0, "span": 10}

    def report_progress(phase: str, message: str, current: int, total: int,
                        base: int, span: int) -> None:
        total = max(1, int(total))
        current = max(0, min(int(current), total))
        percent = base + round(span * current / total)
        percent = max(progress_state["percent"], min(100, percent))
        progress_state["percent"] = percent
        emit_result(progress_path, {
            "Percent": percent,
            "Phase": phase,
            "Message": message,
            "Completed": current,
            "Total": total,
        })

    def on_conversion_progress(current: int, total: int) -> None:
        report_progress("Подготовка кадров", f"Преобразование кадров: {current}/{total}",
                        current, total, 0, 10)

    report_progress("Подготовка кадров", "Подготовка исходного EDF-стека", 0, 1, 0, 10)
    source_dir = work_dir / "input"
    conversion_started = time.perf_counter()
    converted_paths = convert_raw_frames(metadata, raw_paths, source_dir, on_conversion_progress)
    timings.append({"Stage": "Преобразование исходных кадров в PNG", "DurationMilliseconds":
                    (time.perf_counter() - conversion_started) * 1000.0})
    report_progress("Выравнивание", "Подготовка выравнивания", 0, 1, 10, 25)

    action_started = {}

    def get_phase(name: str) -> str:
        lowered = name.lower()
        if "align" in lowered:
            return "Выравнивание"
        if "pyramid" in lowered or "focus" in lowered or "stack" in lowered:
            return "Пирамидальное слияние"
        return "Этап Shine Stacker"

    def on_before_action(action_id: int, name: str) -> None:
        action_started[(int(action_id), str(name))] = time.perf_counter()

    def on_step_counts(_action_id: int, name: str, total: int) -> None:
        task_name = str(name)
        phase = get_phase(task_name)
        if phase == "Выравнивание":
            base, span = 10, 25
        else:
            phase, base, span = "Пирамидальное слияние", 35, 60
        progress_state.update({"task": task_name, "phase": phase, "current": 0,
                               "total": max(1, int(total)), "base": base, "span": span})
        report_progress(phase, f"{phase}: 0/{max(1, int(total))}", 0, total, base, span)

    def on_after_step(_action_id: int, name: str, _step: int) -> None:
        if str(name) != progress_state["task"]:
            return
        current = min(progress_state["total"], progress_state["current"] + 1)
        progress_state["current"] = current
        report_progress(progress_state["phase"],
                        f"{progress_state['phase']}: {current}/{progress_state['total']}",
                        current, progress_state["total"], progress_state["base"],
                        progress_state["span"])

    def on_after_action(action_id: int, name: str) -> None:
        task_name = str(name)
        started = action_started.pop((int(action_id), task_name), None)
        if started is not None and task_name != "MicroLab Shine EDF":
            timings.append({"Stage": f"{get_phase(task_name)} — {task_name}",
                            "DurationMilliseconds": (time.perf_counter() - started) * 1000.0})
        if task_name != progress_state["task"]:
            return
        report_progress(progress_state["phase"], f"{progress_state['phase']}: завершено",
                        progress_state["total"], progress_state["total"],
                        progress_state["base"], progress_state["span"])

    # Shine Stacker stores pyramid intermediates on disk. Keep these in a private
    # temporary directory rather than in the application's installation folder.
    temp_dir = work_dir / "shine-temp"
    temp_dir.mkdir(parents=True, exist_ok=True)
    AppConfig.set("temp_folder_path", str(temp_dir))
    root = str(work_dir)

    callbacks = {
        "before_action": on_before_action,
        "step_counts": on_step_counts,
        "after_step": on_after_step,
        "after_action": on_after_action,
    }
    job = StackJob("MicroLab Shine EDF", root, input_path="input", callbacks=callbacks)
    align = AlignFrames(
        alignment_config={
            "transform": "ALIGN_RIGID",
            "resolution_target": 1.5,
            "border_mode": "BORDER_REPLICATE_BLUR",
            "interpolation": "INTER_CUBIC",
            "abort_abnormal": False,
        },
        plot_matches=False,
    )
    job.add_action(CombinedActions(
        "Shine alignment", [align], output_path="aligned", working_path=root,
        step_process=True,
    ))

    pyramid = PyramidTilesStack(
        max_threads=1,
        tile_size=256,
        n_tiled_layers=4,
        halo_reduction=True,
    )
    # The library's default free-space reserve is tuned for desktop photography.
    # Keep a 1 GiB reserve while it separately checks its calculated working set.
    pyramid.min_free_space_gb = 1
    job.add_action(FocusStack(
        "Shine pyramid EDF", pyramid, output_path="stacked", working_path=root,
        plot_stack=False, prefix="shine_",
    ))

    print(f"MicroLab: Shine Stacker {cv2.__version__}, кадры={len(converted_paths)}", flush=True)
    stack_started = time.perf_counter()
    if not job.run():
        raise RuntimeError("Shine Stacker завершил задание с ошибкой.")
    timings.append({"Stage": "StackJob.run (выравнивание + fusion + внутренняя обвязка)",
                    "DurationMilliseconds": (time.perf_counter() - stack_started) * 1000.0})
    report_progress("Сохранение результата", "Сохранение итогового изображения", 0, 1, 95, 4)

    export_started = time.perf_counter()
    output_dir = work_dir / "stacked"
    outputs = sorted(output_dir.glob("*.png"))
    if len(outputs) != 1:
        raise RuntimeError(f"Ожидался один итоговый PNG, найдено: {len(outputs)}.")
    stacked = cv2.imread(str(outputs[0]), cv2.IMREAD_COLOR)
    if stacked is None or stacked.size == 0:
        raise RuntimeError("Не удалось прочитать итоговое изображение Shine Stacker.")
    height, width = stacked.shape[:2]
    stride = width * 3
    raw_output = work_dir / "result.bgr"
    stacked = stacked.copy(order="C")
    stacked.tofile(raw_output)
    timings.append({"Stage": "Чтение/экспорт итогового изображения", "DurationMilliseconds":
                    (time.perf_counter() - export_started) * 1000.0})
    report_progress("Готово", "Результат Shine Stacker готов", 1, 1, 100, 0)

    return {
        "Width": width,
        "Height": height,
        "Stride": stride,
        "Format": "Bgr24",
        "FrameCount": len(raw_paths),
        "FramesUsed": len(raw_paths),
        "ReferenceFrameIndex": len(raw_paths) // 2,
        "RawFile": raw_output.name,
        "OutputFile": outputs[0].name,
        "Engine": "Shine Stacker PyramidTilesStack + halo reduction",
        "StageTimings": timings,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--input-stack", required=True)
    parser.add_argument("--work-dir", required=True)
    parser.add_argument("--result-json", required=True)
    parser.add_argument("--progress-json", required=True)
    args = parser.parse_args()
    result_json = Path(args.result_json)
    try:
        result = run(Path(args.input_stack), Path(args.work_dir), Path(args.progress_json))
        emit_result(result_json, result)
        print(f"MicroLab: результат готов {result['Width']}x{result['Height']}", flush=True)
        return 0
    except Exception as exc:
        print(f"MicroLab Shine worker error: {exc}", file=sys.stderr, flush=True)
        traceback.print_exc()
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
