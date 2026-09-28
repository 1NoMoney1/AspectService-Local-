namespace AspectService.Infrastructure.Simulation;

/// <summary>Неисправности, которые можно внедрить в симулятор двигателя.</summary>
public enum PumpMotorFault
{
    /// <summary>Исправная работа.</summary>
    None,

    /// <summary>Перегрузка: нагрузка на валу 130 % от номинальной.</summary>
    Overload,

    /// <summary>Отказ охлаждения: установившаяся температура обмотки выше на 50 °C.</summary>
    CoolingFailure,

    /// <summary>Износ подшипника: вибрация растёт на 0,01 мм/с каждую секунду.</summary>
    BearingWear,

    /// <summary>Отказ датчика напряжения: он выдаёт 999,9 В, вне области определения.</summary>
    VoltageSensorFailure,
}
