using System;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Time;

namespace StreamVideo.Core.LowLevelClient
{
    internal interface IReconnectScheduler
    {
        double? NextReconnectTime { get; }
        event Action ReconnectionScheduled;

        void Reset();

        void SetTarget(IReconnectTarget target);

        void Stop();
    }

    internal interface IReconnectTarget
    {
        event ConnectionStateChangeHandler ConnectionStateChanged;
        ConnectionState ConnectionState { get; }
    }
    
    /// <summary>
    /// Schedules next reconnection time based on the past attempts and network availability
    /// </summary>
    internal class ReconnectScheduler : IReconnectScheduler, IDisposable
    {
        public event Action ReconnectionScheduled;
        public ReconnectStrategy ReconnectStrategy { get; private set; } = ReconnectStrategy.Exponential;
        public float ReconnectConstantInterval { get; private set; } = 1;
        public float ReconnectExponentialMinInterval { get; private set; } = 0.25f;
        public float ReconnectExponentialMaxInterval { get; private set; } = 5f;
        public int ReconnectMaxInstantTrials { get; private set; } = 0; //StreamTodo: allow to control this by user

        public double? NextReconnectTime
        {
            get => _nextReconnectTime;
            private set
            {
                var isEqual = _nextReconnectTime.HasValue && value.HasValue &&
                              Math.Abs(_nextReconnectTime.Value - value.Value) < float.Epsilon;
                if (isEqual)
                {
                    return;
                }

                _nextReconnectTime = value;

                if (_nextReconnectTime.HasValue)
                {
                    ReconnectionScheduled?.Invoke();
                }
            }
        }

        public ReconnectScheduler(ITimeService timeService, INetworkMonitor networkMonitor, Func<bool> shouldReconnect,
            Func<double> randomProvider = null)
        {
            _shouldReconnect = shouldReconnect ?? throw new ArgumentNullException(nameof(shouldReconnect));
            _timeService = timeService ?? throw new ArgumentNullException(nameof(timeService));
            _networkMonitor = networkMonitor ?? throw new ArgumentNullException(nameof(networkMonitor));
            _randomProvider = randomProvider ?? _random.NextDouble;

            _networkMonitor.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        }

        //StreamTODO: refactor so that each WS instance creates the reconnector internally and injects its instance
        public void SetTarget(IReconnectTarget target)
        {
            UnsubscribeFromTarget();
            _target = target ?? throw new ArgumentNullException(nameof(target));
            SubscribeToTarget();
        }
        
        public void Dispose()
        {
            Stop();
            UnsubscribeFromTarget();
            _networkMonitor.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        }

        public void SetReconnectStrategySettings(ReconnectStrategy reconnectStrategy, float? exponentialMinInterval,
            float? exponentialMaxInterval, float? constantInterval)
        {
            ReconnectStrategy = reconnectStrategy;

            void ThrowIfLessOrEqualToZero(float value, string name)
            {
                if (value <= 0)
                {
                    throw new ArgumentException($"{name} needs to be greater than zero, given: " + value);
                }
            }

            if (exponentialMinInterval.HasValue)
            {
                ThrowIfLessOrEqualToZero(exponentialMinInterval.Value, nameof(exponentialMinInterval));
                ReconnectExponentialMinInterval = exponentialMinInterval.Value;
            }

            if (exponentialMaxInterval.HasValue)
            {
                ThrowIfLessOrEqualToZero(exponentialMaxInterval.Value, nameof(exponentialMaxInterval));
                ReconnectExponentialMaxInterval = exponentialMaxInterval.Value;
            }

            if (constantInterval.HasValue)
            {
                ThrowIfLessOrEqualToZero(constantInterval.Value, nameof(constantInterval));
                ReconnectConstantInterval = constantInterval.Value;
            }
        }

        public void Reset()
        {
            NextReconnectTime = default;
            _reconnectAttempts = 0;
            _isStopped = false;
        }

        public void Stop()
        {
            NextReconnectTime = default;
            _reconnectAttempts = 0;
            _isStopped = true;
        }

        //StreamTodo: connection info could be split to separate interface
        private readonly ITimeService _timeService;
        private readonly INetworkMonitor _networkMonitor;
        private readonly Random _random = new Random();
        private readonly Func<double> _randomProvider;

        private int _reconnectAttempts;
        private bool _isStopped;
        private double? _nextReconnectTime;
        private Func<bool> _shouldReconnect;
        
        private IReconnectTarget _target;
        
        private void SubscribeToTarget()
        {
            if (_target == null)
            {
                return;
            }
            
            _target.ConnectionStateChanged += OnConnectionStateChanged;
        }

        private void UnsubscribeFromTarget()
        {
            if (_target == null)
            {
                return;
            }
            
            _target.ConnectionStateChanged -= OnConnectionStateChanged;
        }

        private void TryScheduleNextReconnectTime()
        {
            if (NextReconnectTime.HasValue && NextReconnectTime.Value > _timeService.Time)
            {
                return;
            }

            if (_isStopped || ReconnectStrategy == ReconnectStrategy.Never || !_shouldReconnect())
            {
                return;
            }

            double? GetNextReconnectTime()
            {
                if (_reconnectAttempts < ReconnectMaxInstantTrials)
                {
                    return _timeService.Time;
                }

                switch (ReconnectStrategy)
                {
                    case ReconnectStrategy.Exponential:
                        // Match JS coordinator retryInterval (0.25-5s with jitter) bounded by configured min/max.
                        var max = Math.Min(
                            Math.Max(ReconnectExponentialMinInterval, 0.5 + _reconnectAttempts * 2.0),
                            ReconnectExponentialMaxInterval);
                        var min = Math.Min(
                            Math.Max(ReconnectExponentialMinInterval, (_reconnectAttempts - 1) * 2.0),
                            max);
                        var sample = Math.Min(1.0, Math.Max(0.0, _randomProvider()));
                        var interval = min + sample * (max - min);
                        return _timeService.Time + interval;
                    case ReconnectStrategy.Constant:
                        return _timeService.Time + ReconnectConstantInterval;
                    case ReconnectStrategy.Never:
                        return null;
                    default:
                        throw new ArgumentOutOfRangeException(
                            $"Unhandled {nameof(ReconnectStrategy)}: {ReconnectStrategy}");
                }
            }

            NextReconnectTime = GetNextReconnectTime();
            _reconnectAttempts++;
        }

        private void OnConnectionStateChanged(ConnectionState previous, ConnectionState current)
        {
            switch (current)
            {
                case ConnectionState.Disconnected:

                    TryScheduleNextReconnectTime();

                    break;
                case ConnectionState.Connecting:

                    _isStopped = false;
                    NextReconnectTime = default;

                    break;
                case ConnectionState.WaitToReconnect:
                    break;
                case ConnectionState.Connected:

                    OnConnected();

                    break;
                case ConnectionState.Closing:
                    break;
                case ConnectionState.Disconnecting:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(current), current, null);
            }
        }

        private void OnNetworkAvailabilityChanged(bool isNetworkAvailable)
        {
            if (!isNetworkAvailable)
            {
                return;
            }

            if (_target == null ||
                _target.ConnectionState == ConnectionState.Connected ||
                _target.ConnectionState == ConnectionState.Connecting)
            {
                return;
            }

            if (_isStopped || ReconnectStrategy == ReconnectStrategy.Never || !_shouldReconnect())
            {
                return;
            }

            NextReconnectTime = _timeService.Time;
        }

        private void OnConnected()
        {
            _isStopped = false;
            _reconnectAttempts = 0;
            NextReconnectTime = default;
        }
    }
}