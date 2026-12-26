import { useState, useEffect, useCallback } from 'react';
import apiClient from '../api/apiClient';

export function useApi(url, options = {}) {
  const { immediate = true } = options;

  const [state, setState] = useState({
    key: null,
    data: null,
    error: null,
  });
  const [manualUrl, setManualUrl] = useState(null);
  const [refetchIndex, setRefetchIndex] = useState(0);

  const effectiveUrl = immediate ? url : manualUrl;
  const activeKey = effectiveUrl ? `${effectiveUrl}\0${refetchIndex}` : null;

  useEffect(() => {
    if (!activeKey || !effectiveUrl) return;

    const controller = new AbortController();

    (async () => {
      try {
        const response = await apiClient.get(effectiveUrl, {
          signal: controller.signal,
        });
        if (!controller.signal.aborted) {
          setState({ key: activeKey, data: response.data, error: null });
        }
      } catch (err) {
        if (!controller.signal.aborted && err.name !== 'CanceledError') {
          const message = err.response?.data?.error || err.message;
          setState((prev) => ({
            key: activeKey,
            data: prev.data,
            error: message,
          }));
        }
      }
    })();

    return () => {
      controller.abort();
    };
  }, [activeKey, effectiveUrl]);

  const refetch = useCallback(() => {
    if (!url) return;
    if (!immediate) {
      setManualUrl(url);
    }
    setRefetchIndex((prev) => prev + 1);
  }, [url, immediate]);

  const loading = activeKey !== null && state.key !== activeKey;
  const error = state.key === activeKey ? state.error : null;

  return { data: state.data, loading, error, refetch };
}
